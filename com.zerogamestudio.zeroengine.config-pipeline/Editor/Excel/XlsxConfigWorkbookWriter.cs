using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    public sealed partial class XlsxConfigWorkbookWriter
    {
        public const int WorkbookFormatVersion = 2;
        public const string NavigationSheetName = "配置目录";

        private const uint EditableCellStyle = 1U;
        private const uint EditableTextCellStyle = 9U;
        private const uint EditableListCellStyle = 10U;
        private const uint NavigationTitleStyle = 2U;
        private const uint NavigationSubtitleStyle = 3U;
        private const uint NavigationHeaderStyle = 4U;
        private const uint NavigationLinkStyle = 5U;
        private const uint NavigationBodyStyle = 6U;
        private const uint BusinessHeaderStyle = 7U;
        private const uint BusinessHeaderLinkStyle = 8U;
        private const int MaximumTableColumnNameLength = 255;
        private static readonly DateTimeOffset DeterministicPackageTimestamp =
            new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private const string AuthoringOnlyHeaderSuffix = "（仅策划，不导出）";
        private const string ParentKeyHeaderSuffix = "（关联键，不导出）";
        private static readonly string[] AuthoringActionKeys =
        {
            "ADD", "COPY", "DELETE", "RELATION", "TECHNICAL", "HELP"
        };
        private static readonly string[] AuthoringActionLabels =
        {
            "新增",
            "复制",
            "安全删除",
            "编辑关系",
            "高级/技术",
            "帮助"
        };

        public void WriteTemplate(
            Stream destination,
            ConfigSchema schema,
            string configSetId,
            ConfigDocument document = null,
            string workbookBaseHash = null,
            IEnumerable<string> ownedRootProperties = null,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets = null)
        {
            WriteTemplate(
                destination,
                schema,
                configSetId,
                document,
                workbookBaseHash,
                ownedRootProperties,
                authoringSheets,
                false,
                null,
                false);
        }

        public void WriteTemplate(
            Stream destination,
            ConfigSchema schema,
            string configSetId,
            ConfigDocument document,
            string workbookBaseHash,
            IEnumerable<string> ownedRootProperties,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets,
            IReadOnlyDictionary<string, IReadOnlyList<string>> protectedRecordIds,
            bool authoringOperationsEnabled)
        {
            WriteTemplate(
                destination,
                schema,
                configSetId,
                document,
                workbookBaseHash,
                ownedRootProperties,
                authoringSheets,
                false,
                protectedRecordIds,
                authoringOperationsEnabled);
        }

        public void WriteTemplate(
            Stream destination,
            ConfigSchema schema,
            string configSetId,
            ConfigDocument document,
            string workbookBaseHash,
            IEnumerable<string> ownedRootProperties,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets,
            bool macroEnabled)
        {
            WriteTemplate(
                destination,
                schema,
                configSetId,
                document,
                workbookBaseHash,
                ownedRootProperties,
                authoringSheets,
                macroEnabled,
                null,
                false);
        }

        public void WriteTemplate(
            Stream destination,
            ConfigSchema schema,
            string configSetId,
            ConfigDocument document,
            string workbookBaseHash,
            IEnumerable<string> ownedRootProperties,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets,
            bool macroEnabled,
            IReadOnlyDictionary<string, IReadOnlyList<string>> protectedRecordIds,
            bool authoringOperationsEnabled)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (schema == null)
            {
                throw new ArgumentNullException(nameof(schema));
            }

            if (string.IsNullOrWhiteSpace(configSetId))
            {
                throw new ArgumentException("Config set ID is required.", nameof(configSetId));
            }

            List<TableDefinition> tables = DiscoverTables(schema, ownedRootProperties);
            if (tables.Count == 0)
            {
                throw new InvalidOperationException("Schema does not declare any x-zgs-sheet arrays.");
            }

            if (authoringOperationsEnabled && tables.Any(table => table.PrimaryKeys.Count != 1))
                throw new InvalidOperationException("CONFIG_AUTHORING_ACTIONS_COMPOSITE_KEY_UNSUPPORTED: Workbook row actions require a single identity field; use the regular composite-key workbook workflow.");

            if (schema.AuthoringPolicyVersion >= 2)
            {
                foreach (TableDefinition table in tables.Where(table => table.Parent == null && TableVisibility(table) != "inactive"))
                    if (!Enumerable.Range(0, table.ColumnCount).Any(index => IsHiddenAuthoringColumn(table, index)?.Value != true))
                        throw new InvalidOperationException("CONFIG_AUTHORING_ROOT_UNREACHABLE: Active root tables need a visible identity/input; classify individual advanced fields instead of hiding the whole root.");
                if ((authoringSheets == null || !authoringSheets.Any()) && tables.Any(table => table.Parent != null &&
                    (TableVisibility(table) == "technical" || TableVisibility(table) == "advanced")))
                    throw new InvalidOperationException("CONFIG_AUTHORING_RELATION_REQUIRES_GROUP: Group hidden relation tables with their root so the explicit relation/advanced action remains reachable.");
            }

            byte[] packageBytes;
            using (var packageStream = new MemoryStream())
            {
            using (SpreadsheetDocument workbook =
                   SpreadsheetDocument.Create(
                       packageStream,
                       macroEnabled
                           ? SpreadsheetDocumentType.MacroEnabledWorkbook
                           : SpreadsheetDocumentType.Workbook,
                       true))
            {
                WorkbookPart workbookPart = workbook.AddWorkbookPart();
                workbook.ChangeIdOfPart(workbookPart, "rIdWorkbook");
                workbookPart.Workbook = new Workbook();
                AddStyles(workbookPart);
                var workbookView = new WorkbookView();
                workbookPart.Workbook.AppendChild(new BookViews(workbookView));
                var sheets = workbookPart.Workbook.AppendChild(new Sheets());
                uint sheetId = 1;
                AddSchemaSheet(workbookPart, sheets, schema, tables, ref sheetId);
                AddMetaSheet(
                    workbookPart,
                    sheets,
                    schema,
                    configSetId,
                    workbookBaseHash ?? CreateEmptySourceHash(tables),
                    ref sheetId);
                AddEnumSheet(workbookPart, sheets, tables, ref sheetId);
                IReadOnlyList<AuthoringSheetDefinition> groupedSheets =
                    BuildAuthoringSheets(tables, authoringSheets);
                if (groupedSheets.Count == 0)
                {
                    uint navigationSheetIndex = sheetId - 1U;
                    workbookView.ActiveTab = navigationSheetIndex;
                    workbookView.FirstSheet = navigationSheetIndex;
                    AddNavigationSheet(workbookPart, sheets, tables, ref sheetId);
                    for (int tableIndex = 0; tableIndex < tables.Count; tableIndex++)
                    {
                        TableDefinition table = tables[tableIndex];
                        AddDataSheet(
                            workbookPart,
                            sheets,
                            table,
                            FindRows(document, table),
                            false,
                            (uint)tableIndex + 1U,
                            authoringOperationsEnabled,
                            ref sheetId);
                    }
                }
                else
                {
                    uint firstAuthoringSheetIndex = sheetId - 1U;
                    workbookView.ActiveTab = firstAuthoringSheetIndex;
                    workbookView.FirstSheet = firstAuthoringSheetIndex;
                    for (int sheetIndex = 0; sheetIndex < groupedSheets.Count; sheetIndex++)
                    {
                        AddGroupedDataSheet(
                            workbookPart,
                            sheets,
                            groupedSheets[sheetIndex],
                            tables,
                            document,
                            sheetIndex == 0,
                            authoringOperationsEnabled,
                            ref sheetId);
                    }
                }

                AddAuthoringMetadata(
                    workbookPart,
                    tables,
                    authoringOperationsEnabled,
                    protectedRecordIds);

                if (!sheets.Elements<Sheet>().Any(sheet => sheet.State == null || sheet.State.Value == SheetStateValues.Visible))
                    AddNavigationSheet(workbookPart, sheets, tables, ref sheetId);
                uint firstVisible = (uint)sheets.Elements<Sheet>().ToList().FindIndex(sheet =>
                    sheet.State == null || sheet.State.Value == SheetStateValues.Visible);
                workbookView.ActiveTab = firstVisible;
                workbookView.FirstSheet = firstVisible;
                int selectedIndex = 0;
                foreach (Sheet sheet in sheets.Elements<Sheet>())
                {
                    var worksheet = (WorksheetPart)workbookPart.GetPartById(sheet.Id.Value);
                    foreach (SheetView view in worksheet.Worksheet.Descendants<SheetView>()) view.TabSelected = selectedIndex == firstVisible;
                    worksheet.Worksheet.Save();
                    selectedIndex++;
                }
                workbookPart.Workbook.Save();
            }
                packageBytes = packageStream.ToArray();
            }
            WriteDeterministicPackage(packageBytes, destination);
        }

        internal static void WriteDeterministicPackage(byte[] packageBytes, Stream destination)
        {
            using (var sourceStream = new MemoryStream(packageBytes, false))
            using (var sourceArchive = new ZipArchive(sourceStream, ZipArchiveMode.Read, false))
            using (var deterministicStream = new MemoryStream())
            {
                using (var destinationArchive =
                       new ZipArchive(deterministicStream, ZipArchiveMode.Create, true))
                {
                    foreach (ZipArchiveEntry sourceEntry in
                             sourceArchive.Entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal))
                    {
                        ZipArchiveEntry destinationEntry = destinationArchive.CreateEntry(
                            sourceEntry.FullName,
                            CompressionLevel.Optimal);
                        destinationEntry.LastWriteTime = DeterministicPackageTimestamp;
                        using (Stream sourceEntryStream = sourceEntry.Open())
                        using (Stream destinationEntryStream = destinationEntry.Open())
                        {
                            sourceEntryStream.CopyTo(destinationEntryStream);
                        }
                    }
                }

                deterministicStream.Position = 0;
                deterministicStream.CopyTo(destination);
            }
        }

        private static IReadOnlyList<AuthoringSheetDefinition> BuildAuthoringSheets(
            IReadOnlyList<TableDefinition> tables,
            IEnumerable<ConfigAuthoringSheetProfile> authoringSheets)
        {
            if (authoringSheets == null)
            {
                return Array.Empty<AuthoringSheetDefinition>();
            }

            var profiles = authoringSheets.ToList();
            if (profiles.Count == 0)
            {
                return Array.Empty<AuthoringSheetDefinition>();
            }

            var result = new List<AuthoringSheetDefinition>();
            var assigned = new HashSet<TableDefinition>();
            foreach (ConfigAuthoringSheetProfile profile in profiles)
            {
                var roots = new HashSet<string>(profile.Tables, StringComparer.Ordinal);
                List<TableDefinition> grouped = tables
                    .Where(table => roots.Contains(table.RootPropertyName))
                    .ToList();
                if (grouped.Count == 0 || grouped.Any(table => !assigned.Add(table)))
                {
                    throw new InvalidOperationException(
                        "Every authoring Sheet must own one or more unique declared tables.");
                }

                result.Add(new AuthoringSheetDefinition(profile.Name, grouped));
            }

            if (assigned.Count != tables.Count)
            {
                throw new InvalidOperationException(
                    "Authoring Sheets must cover every workbook table exactly once.");
            }

            return result;
        }

        private static List<TableDefinition> DiscoverTables(
            ConfigSchema schema,
            IEnumerable<string> ownedRootProperties)
        {
            var tables = new List<TableDefinition>();
            var sheetNames = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> owned = ownedRootProperties == null
                ? null
                : new HashSet<string>(ownedRootProperties, StringComparer.Ordinal);
            foreach (ConfigSchemaProperty property in schema.Root.Properties)
            {
                if (owned != null && !owned.Contains(property.Name))
                {
                    continue;
                }

                ConfigSchemaNode arraySchema = property.Schema;
                if (arraySchema.Type != ConfigSchemaType.Array ||
                    string.IsNullOrEmpty(arraySchema.Sheet) ||
                    arraySchema.Items?.Type != ConfigSchemaType.Object)
                {
                    continue;
                }

                AddTable(tables, sheetNames, property.Name, property.Name, arraySchema, null);
            }

            if (owned != null && !owned.SetEquals(tables.Select(table => table.RootPropertyName)))
            {
                throw new InvalidOperationException(
                    "Workbook ownership names must match declared top-level x-zgs-sheet tables.");
            }

            return tables;
        }

        private static void AddTable(
            List<TableDefinition> tables,
            HashSet<string> sheetNames,
            string rootPropertyName,
            string propertyName,
            ConfigSchemaNode arraySchema,
            TableDefinition parent)
        {
            if (arraySchema.Items?.Type != ConfigSchemaType.Object ||
                string.IsNullOrEmpty(arraySchema.Sheet) ||
                !sheetNames.Add(arraySchema.Sheet) ||
                IsReservedSheetName(arraySchema.Sheet))
            {
                throw new InvalidOperationException("Every table requires a unique sheet and object items schema.");
            }

            var fields = new List<FieldDefinition>();
            AddScalarFields(arraySchema.Items, string.Empty, true, fields);
            List<FieldDefinition> primaryKeys = fields
                .Where(field => field.Schema.PrimaryKey)
                .ToList();
            if (primaryKeys.Count == 0 ||
                primaryKeys.Any(primaryKey =>
                    primaryKey.Schema.Type != ConfigSchemaType.String || primaryKey.Name.Contains(".")))
            {
                throw new InvalidOperationException(
                    "Every table requires one or more top-level string primary keys.");
            }

            if (parent != null && parent.PrimaryKeys.Count != 1)
            {
                throw new InvalidOperationException(
                    "Child tables currently require a parent table with exactly one primary key.");
            }

            if (parent != null &&
                (string.IsNullOrEmpty(arraySchema.ParentKey) ||
                 string.IsNullOrEmpty(arraySchema.OrderField) ||
                 fields.Any(field => field.Name == arraySchema.ParentKey) ||
                 !fields.Any(field => field.Name == arraySchema.OrderField)))
            {
                throw new InvalidOperationException(
                    "Child tables require a synthetic parent key and explicit order field.");
            }

            var table = new TableDefinition(
                rootPropertyName,
                propertyName,
                arraySchema.Sheet,
                arraySchema,
                fields,
                primaryKeys,
                parent);
            tables.Add(table);
            foreach (ConfigSchemaProperty child in arraySchema.Items.Properties
                         .Where(field => field.Schema.Type == ConfigSchemaType.Array && field.Schema.InlineValueField == null))
            {
                AddTable(tables, sheetNames, rootPropertyName, child.Name, child.Schema, table);
            }
        }

        private static void AddScalarFields(
            ConfigSchemaNode objectSchema,
            string prefix,
            bool parentRequired,
            List<FieldDefinition> fields)
        {
            foreach (ConfigSchemaProperty property in objectSchema.Properties)
            {
                string path = string.IsNullOrEmpty(prefix)
                    ? property.Name
                    : prefix + "." + property.Name;
                bool required = parentRequired && objectSchema.IsRequired(property.Name);
                if (property.Schema.Type == ConfigSchemaType.Object)
                {
                    AddScalarFields(property.Schema, path, required, fields);
                }
                else if (property.Schema.Type != ConfigSchemaType.Array || property.Schema.InlineValueField != null)
                {
                    fields.Add(new FieldDefinition(path, property.Schema, required));
                }
            }
        }
    }
}
