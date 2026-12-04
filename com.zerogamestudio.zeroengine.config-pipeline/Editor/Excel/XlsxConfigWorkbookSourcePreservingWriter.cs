using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    /// <summary>
    /// Updates the pipeline-owned table ranges in a copy of an authoring workbook.
    /// The source package remains the base package so VBA, code names, defined names,
    /// drawings, comments and other designer-owned parts are retained.
    /// </summary>
    internal static partial class XlsxConfigWorkbookSourcePreservingWriter
    {
        private static readonly HashSet<string> PipelineSheets =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "_zgs_schema",
                "_zgs_meta",
                "_zgs_lists",
                XlsxConfigWorkbookWriter.NavigationSheetName
            };
        private static readonly string[] PipelineDefinedNamePrefixes =
        {
            "ZGS_ENUM_", "ZGS_ACTION_", "ZGS_META_"
        };

        public static void WriteCandidate(
            string sourcePath,
            string destinationPath,
            ConfigSchema schema,
            string configSetId,
            ConfigDocument document,
            string workbookBaseHash,
            IEnumerable<string> ownedRootProperties,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets,
            bool macroEnabled,
            IReadOnlyDictionary<string, IReadOnlyList<string>> protectedRecordIds = null,
            bool authoringOperationsEnabled = false)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                throw new ArgumentException("Source workbook path is required.", nameof(sourcePath));
            }

            if (string.IsNullOrWhiteSpace(destinationPath))
            {
                throw new ArgumentException(
                    "Destination workbook path is required.",
                    nameof(destinationPath));
            }

            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException("Source workbook was not found.", sourcePath);
            }

            string destination = Path.GetFullPath(destinationPath);
            string source = Path.GetFullPath(sourcePath);
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "A source-preserving candidate cannot overwrite its source workbook.");
            }

            using (SpreadsheetDocument sourceWorkbook =
                   SpreadsheetDocument.Open(source, false))
            {
                XlsxConfigSourceReader.ValidateSafeAuthoringPackage(
                    sourceWorkbook,
                    macroEnabled,
                    sourcePath);
            }

            string parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException(
                    "Destination workbook must have a parent directory.");
            }

            Directory.CreateDirectory(parent);
            string temporary = Path.Combine(
                parent,
                "." + Path.GetFileName(destination) + ".writing." +
                Guid.NewGuid().ToString("N"));
            File.Copy(source, temporary, false);
            try
            {
                using (var template = new MemoryStream())
                {
                    new XlsxConfigWorkbookWriter().WriteTemplate(
                        template,
                        schema,
                        configSetId,
                        document,
                        workbookBaseHash,
                        ownedRootProperties,
                        authoringSheets,
                        macroEnabled,
                        protectedRecordIds,
                        authoringOperationsEnabled);
                    template.Position = 0;

                    using (SpreadsheetDocument sourceWorkbook =
                           SpreadsheetDocument.Open(temporary, true))
                    using (SpreadsheetDocument generatedWorkbook =
                           SpreadsheetDocument.Open(template, false))
                    {
                        XlsxConfigSourceReader.ValidateSafeAuthoringPackage(
                            sourceWorkbook,
                            macroEnabled,
                            sourcePath);
                        MergeWorkbook(sourceWorkbook, generatedWorkbook);
                    }
                }

                if (File.Exists(destination))
                {
                    PromoteOverExisting(temporary, destination);
                }
                else
                {
                    File.Move(temporary, destination);
                }
            }
            catch
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }

                throw;
            }
        }

        private static void PromoteOverExisting(
            string temporary,
            string destination)
        {
            try
            {
                File.Replace(temporary, destination, null);
                return;
            }
            catch (Exception exception) when (
                exception is UnauthorizedAccessException ||
                exception is PlatformNotSupportedException)
            {
                // Some supported filesystems deny Replace even when same-directory
                // renames are available. Keep the reviewed destination recoverable.
            }

            string backup = destination + ".replacing." + Guid.NewGuid().ToString("N");
            File.Move(destination, backup);
            try
            {
                File.Move(temporary, destination);
                File.Delete(backup);
            }
            catch
            {
                if (File.Exists(destination) && !File.Exists(temporary))
                {
                    File.Move(destination, temporary);
                }

                if (!File.Exists(destination) && File.Exists(backup))
                {
                    File.Move(backup, destination);
                }

                throw;
            }
        }

        private static void MergeWorkbook(
            SpreadsheetDocument sourceWorkbook,
            SpreadsheetDocument generatedWorkbook)
        {
            WorkbookPart sourcePart = sourceWorkbook.WorkbookPart ??
                                       throw new InvalidDataException(
                                           "Source workbook part is missing.");
            WorkbookPart generatedPart = generatedWorkbook.WorkbookPart ??
                                         throw new InvalidDataException(
                                             "Generated workbook part is missing.");

            XlsxConfigSourceReader.ValidateWorkbookTableIds(
                sourceWorkbook,
                null);
            XlsxConfigSourceReader.ValidateWorkbookTableIds(
                generatedWorkbook,
                null);
            AuthoringFidelitySnapshot fidelity = AuthoringFidelitySnapshot.Capture(
                sourcePart,
                generatedPart);
            RemapGeneratedStyleIndexes(sourcePart, generatedPart);

            Dictionary<string, WorksheetPart> sourceSheets = WorksheetMap(sourcePart);
            Dictionary<string, WorksheetPart> generatedSheets = WorksheetMap(generatedPart);
            string removedBusinessSheet = sourceSheets.Keys.FirstOrDefault(name =>
                !PipelineSheets.Contains(name) && !generatedSheets.ContainsKey(name));
            if (!string.IsNullOrEmpty(removedBusinessSheet))
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_REMOVED_SHEET_REQUIRES_MIGRATION: " +
                    removedBusinessSheet);
            }

            foreach (KeyValuePair<string, WorksheetPart> generatedSheet in generatedSheets)
            {
                if (!sourceSheets.TryGetValue(generatedSheet.Key, out WorksheetPart sourceSheet))
                {
                    if (PipelineSheets.Contains(generatedSheet.Key) && generatedSheet.Key != XlsxConfigWorkbookWriter.NavigationSheetName)
                    {
                        throw new InvalidDataException(
                            "Source workbook is missing pipeline worksheet '" +
                            generatedSheet.Key + "'.");
                    }

                    AddGeneratedBusinessSheet(
                        sourcePart,
                        generatedPart,
                        generatedSheet.Key,
                        generatedSheet.Value);
                    continue;
                }

                if (PipelineSheets.Contains(generatedSheet.Key))
                {
                    // These sheets are pipeline-owned and have no worksheet relationships.
                    // Replacing only their XML keeps all source workbook parts intact.
                    string codeName = CodeName(sourceSheet);
                    Worksheet replacement =
                        (Worksheet)generatedSheet.Value.Worksheet.CloneNode(true);
                    RestoreCodeName(replacement, codeName);
                    sourceSheet.Worksheet = replacement;
                    sourceSheet.Worksheet.Save();
                    continue;
                }

                if (HasAuthoringActions(generatedPart, generatedSheet.Key))
                {
                    MergeAuthoringActions(sourcePart, generatedPart, generatedSheet.Key,
                        sourceSheet, generatedSheet.Value);
                }

                MergeManagedTables(sourcePart, sourceSheet, generatedSheet.Value);
            }

            foreach (Sheet generatedSheet in generatedPart.Workbook.Sheets.Elements<Sheet>())
            {
                Sheet target = sourcePart.Workbook.Sheets.Elements<Sheet>().Single(sheet => sheet.Name.Value == generatedSheet.Name.Value);
                target.State = generatedSheet.State == null ? null : new EnumValue<SheetStateValues>(generatedSheet.State.Value);
                if (target.State != null && target.State.Value != SheetStateValues.Visible)
                {
                    var worksheet = (WorksheetPart)sourcePart.GetPartById(target.Id.Value);
                    foreach (SheetView view in worksheet.Worksheet.Descendants<SheetView>()) view.TabSelected = false;
                    worksheet.Worksheet.Save();
                }
            }
            var allSheets = sourcePart.Workbook.Sheets.Elements<Sheet>().ToList();
            int firstVisible = allSheets.FindIndex(sheet => sheet.State == null || sheet.State.Value == SheetStateValues.Visible);
            foreach (WorkbookView view in sourcePart.Workbook.Descendants<WorkbookView>())
            {
                int selected = (int)(view.ActiveTab?.Value ?? 0);
                if (selected >= allSheets.Count || (allSheets[selected].State != null && allSheets[selected].State.Value != SheetStateValues.Visible))
                    view.ActiveTab = view.FirstSheet = (uint)firstVisible;
            }
            MergePipelineDefinedNames(sourcePart, generatedPart);
            fidelity.Verify(sourcePart);
            sourcePart.Workbook.Save();
        }

        private static HashSet<string> AuthoringActionCells(WorkbookPart workbook, string sheetName)
        {
            string prefix = "'" + sheetName.Replace("'", "''") + "'!";
            string unquotedPrefix = sheetName + "!";
            return new HashSet<string>((workbook.Workbook.GetFirstChild<DefinedNames>()?
                    .Elements<DefinedName>() ?? Enumerable.Empty<DefinedName>())
                .Where(name => name.Name?.Value?.StartsWith("ZGS_ACTION_", StringComparison.Ordinal) == true
                    && ((name.Text ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal)
                        || (name.Text ?? string.Empty).StartsWith(unquotedPrefix, StringComparison.Ordinal)))
                .Select(name => name.Text.Substring(name.Text.StartsWith(prefix, StringComparison.Ordinal)
                    ? prefix.Length : unquotedPrefix.Length).Replace("$", string.Empty)),
                StringComparer.Ordinal);
        }

        private static void MergeAuthoringActions(WorkbookPart sourcePart, WorkbookPart generatedPart,
            string sheetName, WorksheetPart sourceSheet, WorksheetPart generatedSheet)
        {
            HashSet<string> oldCells = AuthoringActionCells(sourcePart, sheetName);
            HashSet<string> newCells = AuthoringActionCells(generatedPart, sheetName);
            SheetData data = sourceSheet.Worksheet.GetFirstChild<SheetData>();
            Row row = data.Elements<Row>().FirstOrDefault(value => value.RowIndex?.Value == 1U);
            if (row == null)
            {
                row = new Row { RowIndex = 1U, Height = 24D, CustomHeight = true };
                data.PrependChild(row);
            }
            foreach (Cell cell in row.Elements<Cell>().ToArray())
            {
                string reference = cell.CellReference?.Value;
                if (newCells.Contains(reference) && !oldCells.Contains(reference) &&
                    (cell.CellFormula != null || !string.IsNullOrEmpty(cell.InnerText)))
                    throw new InvalidDataException("CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: action " +
                        sheetName + "!" + reference + " overlaps designer content.");
                if (oldCells.Contains(reference) || newCells.Contains(reference)) cell.Remove();
            }
            foreach (Cell cell in generatedSheet.Worksheet.Descendants<Cell>()
                         .Where(value => newCells.Contains(value.CellReference?.Value)))
            {
                Cell next = row.Elements<Cell>().FirstOrDefault(value =>
                    ColumnOf(value.CellReference?.Value) > ColumnOf(cell.CellReference?.Value));
                if (next == null) row.Append(cell.CloneNode(true));
                else row.InsertBefore(cell.CloneNode(true), next);
            }
        }

        private static void AddGeneratedBusinessSheet(
            WorkbookPart sourcePart,
            WorkbookPart generatedPart,
            string sheetName,
            WorksheetPart generatedSheet)
        {
            if (generatedSheet.Parts.Any(pair =>
                    !(pair.OpenXmlPart is TableDefinitionPart)) ||
                generatedSheet.ExternalRelationships.Any() ||
                generatedSheet.HyperlinkRelationships.Any())
            {
                throw new InvalidDataException(
                    "Generated worksheet contains unsupported authoring relationships: " +
                    sheetName);
            }

            WorksheetPart addedSheet = sourcePart.AddNewPart<WorksheetPart>();
            Worksheet worksheet = (Worksheet)generatedSheet.Worksheet.CloneNode(true);
            var relationshipIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (TableDefinitionPart generatedTable in
                     generatedSheet.TableDefinitionParts)
            {
                TableDefinitionPart addedTable =
                    addedSheet.AddNewPart<TableDefinitionPart>();
                addedTable.Table = (Table)generatedTable.Table.CloneNode(true);
                addedTable.Table.Id = NextAvailableTableId(sourcePart);
                addedTable.Table.Save();
                relationshipIds.Add(
                    generatedSheet.GetIdOfPart(generatedTable),
                    addedSheet.GetIdOfPart(addedTable));
            }

            TableParts tableParts = worksheet.GetFirstChild<TableParts>();
            if (tableParts != null)
            {
                foreach (TablePart tablePart in tableParts.Elements<TablePart>())
                {
                    if (string.IsNullOrEmpty(tablePart.Id?.Value) ||
                        !relationshipIds.TryGetValue(
                            tablePart.Id.Value,
                            out string relationshipId))
                    {
                        throw new InvalidDataException(
                            "Generated worksheet contains an invalid table relationship: " +
                            sheetName);
                    }

                    tablePart.Id = relationshipId;
                }
            }

            addedSheet.Worksheet = worksheet;
            addedSheet.Worksheet.Save();
            Sheet generatedReference = generatedPart.Workbook.Sheets.Elements<Sheet>()
                .Single(sheet => string.Equals(
                    sheet.Id?.Value,
                    generatedPart.GetIdOfPart(generatedSheet),
                    StringComparison.Ordinal));
            uint nextSheetId = sourcePart.Workbook.Sheets.Elements<Sheet>()
                .Select(sheet => sheet.SheetId?.Value ?? 0U)
                .DefaultIfEmpty(0U)
                .Max() + 1U;
            sourcePart.Workbook.Sheets.Append(new Sheet
            {
                Id = sourcePart.GetIdOfPart(addedSheet),
                SheetId = nextSheetId,
                Name = sheetName,
                State = generatedReference.State
            });
        }

        private static Dictionary<string, WorksheetPart> WorksheetMap(WorkbookPart workbookPart)
        {
            var result = new Dictionary<string, WorksheetPart>(StringComparer.Ordinal);
            Sheets sheets = workbookPart.Workbook.Sheets ??
                            throw new InvalidDataException("Workbook sheets are missing.");
            foreach (Sheet sheet in sheets.Elements<Sheet>())
            {
                if (string.IsNullOrEmpty(sheet.Name?.Value) ||
                    string.IsNullOrEmpty(sheet.Id?.Value))
                {
                    throw new InvalidDataException("Workbook contains an invalid sheet reference.");
                }

                WorksheetPart worksheet = workbookPart.GetPartById(sheet.Id.Value) as WorksheetPart;
                if (worksheet == null || result.ContainsKey(sheet.Name.Value))
                {
                    throw new InvalidDataException(
                        "Workbook contains an invalid or duplicate worksheet.");
                }

                result.Add(sheet.Name.Value, worksheet);
            }

            return result;
        }

        private static void MergeManagedTables(
            WorkbookPart sourcePart,
            WorksheetPart sourceSheet,
            WorksheetPart generatedSheet)
        {
            List<ManagedTableState> sourceTables = ManagedTableStates(sourceSheet);
            List<ManagedTableState> generatedTables = ManagedTableStates(generatedSheet);
            var matches = new Dictionary<ManagedTableState, ManagedTableState>();
            var usedSourceTables = new HashSet<ManagedTableState>();

            foreach (ManagedTableState generatedTable in generatedTables)
            {
                ManagedTableState exact = sourceTables.SingleOrDefault(sourceTable =>
                    !usedSourceTables.Contains(sourceTable) &&
                    string.Equals(
                        sourceTable.Name,
                        generatedTable.Name,
                        StringComparison.Ordinal));
                if (exact != null)
                {
                    matches.Add(generatedTable, exact);
                    usedSourceTables.Add(exact);
                }
            }

            foreach (ManagedTableState generatedTable in generatedTables.Where(
                         table => !matches.ContainsKey(table)))
            {
                List<ManagedTableState> logicalMatches = sourceTables.Where(sourceTable =>
                        !usedSourceTables.Contains(sourceTable) &&
                        string.Equals(
                            LogicalTableName(sourceTable.Name),
                            LogicalTableName(generatedTable.Name),
                            StringComparison.Ordinal))
                    .ToList();
                if (logicalMatches.Count == 1)
                {
                    matches.Add(generatedTable, logicalMatches[0]);
                    usedSourceTables.Add(logicalMatches[0]);
                }
            }

            foreach (ManagedTableState generatedTable in generatedTables.Where(
                         table => !matches.ContainsKey(table)))
            {
                List<ManagedTableState> placementMatches = sourceTables.Where(sourceTable =>
                        !usedSourceTables.Contains(sourceTable) &&
                        sourceTable.FirstColumn == generatedTable.FirstColumn)
                    .ToList();
                if (placementMatches.Count == 1)
                {
                    matches.Add(generatedTable, placementMatches[0]);
                    usedSourceTables.Add(placementMatches[0]);
                }
            }

            var targets = new List<ManagedTableTarget>();
            foreach (KeyValuePair<ManagedTableState, ManagedTableState> match in matches)
            {
                targets.Add(new ManagedTableTarget(match.Key, match.Value));
            }

            int[] existingRowOffsets = targets.Select(target => target.RowOffset)
                .Distinct()
                .ToArray();
            if (existingRowOffsets.Length > 1 &&
                generatedTables.Any(table => !matches.ContainsKey(table)))
            {
                throw new InvalidDataException(
                    "New pipeline tables cannot be placed because existing tables use " +
                    "different authoring row offsets.");
            }

            int newTableRowOffset = existingRowOffsets.Length == 1
                ? existingRowOffsets[0]
                : 0;
            foreach (ManagedTableState generatedTable in generatedTables.Where(
                         table => !matches.ContainsKey(table)))
            {
                targets.Add(new ManagedTableTarget(
                    generatedTable,
                    null,
                    newTableRowOffset));
            }

            if (targets.Any(target => target.ColumnOffset != 0))
            {
                throw new InvalidDataException(
                    "Pipeline table column relocation requires an explicit workbook migration.");
            }

            EnsureManagedTargetsAreSafe(sourcePart, sourceSheet, targets);
            var sourcePlacements = targets.Where(target => target.Source != null)
                .Select(target =>
                    new ManagedTablePlacement(
                        target.Source.FirstColumn,
                        target.Source.FirstRow,
                        target.Source.LastColumn,
                        target.Source.FirstColumn,
                        target.Source.FirstRow,
                        target.Source.LastColumn))
                .ToList();

            foreach (ManagedTableState removedTable in sourceTables.Where(
                         table => !usedSourceTables.Contains(table)))
            {
                DetachManagedTablePreservingCells(sourceSheet, removedTable);
            }

            foreach (ManagedTableTarget target in targets)
            {
                ReplaceManagedCells(
                    sourceSheet,
                    generatedSheet,
                    target.FirstColumn,
                    target.ManagedFirstRow,
                    Math.Max(
                        target.Source?.LastColumn ?? target.LastColumn,
                        target.LastColumn),
                    target.Source?.LastRow ?? target.LastRow,
                    target.Generated.ManagedFirstRow,
                    target.Generated.LastRow,
                    target.RowOffset);
                UpsertManagedTable(sourcePart, sourceSheet, target);
            }

            MergeManagedColumnVisibility(sourceSheet, generatedSheet, targets);

            MergeManagedDataValidations(
                sourceSheet,
                generatedSheet,
                sourcePlacements,
                targets.Select(target => target.Placement).ToList());
            sourceSheet.Worksheet.Save();
        }

        private static void MergeManagedColumnVisibility(WorksheetPart source, WorksheetPart generated,
            IEnumerable<ManagedTableTarget> targets)
        {
            Columns sourceColumns = source.Worksheet.GetFirstChild<Columns>();
            if (sourceColumns == null)
            {
                sourceColumns = new Columns();
                source.Worksheet.InsertBefore(sourceColumns, source.Worksheet.GetFirstChild<SheetData>());
            }
            Columns generatedColumns = generated.Worksheet.GetFirstChild<Columns>();
            if (generatedColumns == null) return;
            foreach (ManagedTableTarget target in targets)
            for (uint index = (uint)target.FirstColumn; index <= target.LastColumn; index++)
            {
                Column expected = generatedColumns.Elements<Column>().FirstOrDefault(column =>
                    column.Min.Value <= index && column.Max.Value >= index);
                if (expected == null) continue;
                Column original = sourceColumns.Elements<Column>().FirstOrDefault(column =>
                    column.Min.Value <= index && column.Max.Value >= index);
                var current = original == null ? new Column { Width = expected.Width, CustomWidth = true }
                    : (Column)original.CloneNode(true);
                if (original != null)
                {
                    if (original.Min.Value < index)
                    {
                        var left = (Column)original.CloneNode(true);
                        left.Max = index - 1;
                        sourceColumns.InsertBefore(left, original);
                    }
                    if (original.Max.Value > index)
                    {
                        var right = (Column)original.CloneNode(true);
                        right.Min = index + 1;
                        sourceColumns.InsertAfter(right, original);
                    }
                    original.Remove();
                }
                current.Min = current.Max = index;
                // OpenXML omits Hidden for visible columns; it must also clear a legacy hidden state.
                current.Hidden = expected.Hidden?.Value ?? false;
                Column next = sourceColumns.Elements<Column>().FirstOrDefault(column => column.Min.Value > index);
                if (next == null) sourceColumns.Append(current);
                else sourceColumns.InsertBefore(current, next);
            }
        }
    }
}
