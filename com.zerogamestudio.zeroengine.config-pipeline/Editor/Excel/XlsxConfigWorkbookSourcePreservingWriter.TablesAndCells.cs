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
    internal static partial class XlsxConfigWorkbookSourcePreservingWriter
    {
        private static string DefinedNameKey(DefinedName name)
        {
            string value = name.Name?.Value ?? string.Empty;
            string localSheet = name.LocalSheetId?.Value.ToString(
                                    System.Globalization.CultureInfo.InvariantCulture) ??
                                string.Empty;
            return value + "\u0000" + localSheet;
        }

        private static string CodeName(WorksheetPart worksheetPart)
        {
            SheetProperties properties =
                worksheetPart.Worksheet.GetFirstChild<SheetProperties>();
            return properties?.CodeName?.Value;
        }

        private static void RestoreCodeName(Worksheet worksheet, string codeName)
        {
            if (string.IsNullOrEmpty(codeName))
            {
                return;
            }

            SheetProperties properties = worksheet.GetFirstChild<SheetProperties>();
            if (properties == null)
            {
                properties = new SheetProperties();
                worksheet.PrependChild(properties);
            }

            properties.CodeName = codeName;
        }

        private static Dictionary<string, TableDefinitionPart> TableMap(
            WorksheetPart worksheetPart)
        {
            var result = new Dictionary<string, TableDefinitionPart>(StringComparer.Ordinal);
            foreach (TableDefinitionPart tablePart in worksheetPart.TableDefinitionParts)
            {
                string name = tablePart.Table?.Name?.Value ??
                              tablePart.Table?.DisplayName?.Value;
                if (string.IsNullOrEmpty(name) || result.ContainsKey(name))
                {
                    throw new InvalidDataException(
                        "Worksheet contains an invalid or duplicate pipeline table.");
                }

                result.Add(name, tablePart);
            }

            return result;
        }

        private static void DetachManagedTablePreservingCells(
            WorksheetPart worksheetPart,
            ManagedTableState table)
        {
            string relationshipId = worksheetPart.GetIdOfPart(table.Part);
            TableParts tableParts = worksheetPart.Worksheet.GetFirstChild<TableParts>();
            TablePart relationship = tableParts?.Elements<TablePart>()
                .SingleOrDefault(value => string.Equals(
                    value.Id?.Value,
                    relationshipId,
                    StringComparison.Ordinal));
            relationship?.Remove();
            if (tableParts != null)
            {
                tableParts.Count = (uint)tableParts.ChildElements.Count;
                if (!tableParts.ChildElements.Any())
                {
                    tableParts.Remove();
                }
            }

            worksheetPart.DeletePart(table.Part);
        }

        private static void UpsertManagedTable(
            WorkbookPart workbookPart,
            WorksheetPart worksheetPart,
            ManagedTableTarget target)
        {
            Table table = (Table)target.Generated.Part.Table.CloneNode(true);
            string reference = RangeReference(
                target.FirstColumn,
                target.FirstRow,
                target.LastColumn,
                target.LastRow);
            table.Reference = reference;
            if (table.AutoFilter != null)
            {
                table.AutoFilter.Reference = reference;
            }

            if (target.Source != null)
            {
                uint sourceId = target.Source.Part.Table.Id?.Value ?? 0U;
                table.Id = sourceId == 0U
                    ? NextAvailableTableId(workbookPart)
                    : sourceId;
                target.Source.Part.Table = table;
                target.Source.Part.Table.Save();
                return;
            }

            table.Id = NextAvailableTableId(workbookPart);
            TableDefinitionPart added =
                worksheetPart.AddNewPart<TableDefinitionPart>();
            added.Table = table;
            added.Table.Save();
            TableParts tableParts = worksheetPart.Worksheet.GetFirstChild<TableParts>();
            if (tableParts == null)
            {
                tableParts = new TableParts();
                WorksheetExtensionList extensions =
                    worksheetPart.Worksheet.GetFirstChild<WorksheetExtensionList>();
                if (extensions == null)
                {
                    worksheetPart.Worksheet.Append(tableParts);
                }
                else
                {
                    worksheetPart.Worksheet.InsertBefore(tableParts, extensions);
                }
            }

            tableParts.Append(new TablePart
            {
                Id = worksheetPart.GetIdOfPart(added)
            });
            tableParts.Count = (uint)tableParts.ChildElements.Count;
        }

        private static uint NextAvailableTableId(WorkbookPart workbookPart)
        {
            var used = new HashSet<uint>(workbookPart.WorksheetParts
                .SelectMany(sheet => sheet.TableDefinitionParts)
                .Select(part => part.Table?.Id?.Value ?? 0U)
                .Where(value => value != 0U));
            uint candidate = 1U;
            while (used.Contains(candidate))
            {
                candidate++;
                if (candidate == 0U)
                {
                    throw new InvalidDataException(
                        "Workbook has no available Excel table ID.");
                }
            }

            return candidate;
        }

        private static void ReplaceManagedCells(
            WorksheetPart sourceSheet,
            WorksheetPart generatedSheet,
            int firstColumn,
            uint firstRow,
            int lastColumn,
            uint sourceLastRow,
            uint generatedFirstRow,
            uint generatedLastRow,
            int rowOffset)
        {
            SheetData sourceData = sourceSheet.Worksheet.GetFirstChild<SheetData>() ??
                                    throw new InvalidDataException(
                                        "Source worksheet data is missing.");
            SheetData generatedData = generatedSheet.Worksheet.GetFirstChild<SheetData>() ??
                                      throw new InvalidDataException(
                                          "Generated worksheet data is missing.");

            Dictionary<uint, Row> sourceRows = sourceData.Elements<Row>()
                .Where(row => row.RowIndex.HasValue)
                .ToDictionary(row => row.RowIndex.Value);
            Dictionary<uint, Row> generatedRows = generatedData.Elements<Row>()
                .Where(row => row.RowIndex.HasValue)
                .ToDictionary(row => row.RowIndex.Value);
            long mappedGeneratedLastRow = (long)generatedLastRow + rowOffset;
            uint endRow = Math.Max(
                sourceLastRow,
                mappedGeneratedLastRow > uint.MaxValue
                    ? uint.MaxValue
                    : (uint)mappedGeneratedLastRow);
            var affectedRows = new SortedSet<uint>(sourceRows.Keys.Where(row =>
                row >= firstRow && row <= endRow));
            foreach (uint generatedRowIndex in generatedRows.Keys.Where(row =>
                         row >= generatedFirstRow && row <= generatedLastRow))
            {
                long mappedRow = (long)generatedRowIndex + rowOffset;
                if (mappedRow >= firstRow && mappedRow <= endRow)
                {
                    affectedRows.Add((uint)mappedRow);
                }
            }

            foreach (uint rowIndex in affectedRows)
            {
                sourceRows.TryGetValue(rowIndex, out Row sourceRow);
                long generatedRowNumber = (long)rowIndex - rowOffset;
                Row generatedRow = generatedRowNumber >= 0L &&
                                   generatedRowNumber <= uint.MaxValue &&
                                   generatedRows.TryGetValue(
                                       (uint)generatedRowNumber,
                                       out Row mappedGeneratedRow)
                    ? mappedGeneratedRow
                    : null;
                if (sourceRow == null && generatedRow == null)
                {
                    continue;
                }

                bool createdSourceRow = sourceRow == null;
                if (sourceRow == null)
                {
                    sourceRow = new Row { RowIndex = rowIndex };
                    sourceData.Append(sourceRow);
                    sourceRows.Add(rowIndex, sourceRow);
                }

                foreach (Cell cell in sourceRow.Elements<Cell>().ToList())
                {
                    int column = ColumnOf(cell.CellReference?.Value);
                    if (column >= firstColumn && column <= lastColumn)
                    {
                        sourceRow.RemoveChild(cell);
                    }
                }

                if (generatedRow != null)
                {
                    foreach (Cell generatedCell in generatedRow.Elements<Cell>())
                    {
                        int column = ColumnOf(generatedCell.CellReference?.Value);
                        if (column >= firstColumn && column <= lastColumn)
                        {
                            Cell mappedCell = (Cell)generatedCell.CloneNode(true);
                            mappedCell.CellReference = ColumnName(column) +
                                                       rowIndex.ToString(
                                                           System.Globalization.CultureInfo.InvariantCulture);
                            sourceRow.Append(mappedCell);
                        }
                    }
                }

                List<Cell> ordered = sourceRow.Elements<Cell>()
                    .OrderBy(cell => ColumnOf(cell.CellReference?.Value))
                    .ToList();
                foreach (Cell cell in ordered)
                {
                    sourceRow.RemoveChild(cell);
                }

                foreach (Cell cell in ordered)
                {
                    sourceRow.Append(cell);
                }

                if (createdSourceRow && !sourceRow.ChildElements.Any())
                {
                    sourceData.RemoveChild(sourceRow);
                }
            }

            List<Row> orderedRows = sourceData.Elements<Row>()
                .OrderBy(row => row.RowIndex?.Value ?? 0U)
                .ToList();
            foreach (Row row in orderedRows)
            {
                sourceData.RemoveChild(row);
            }

            foreach (Row row in orderedRows)
            {
                sourceData.Append(row);
            }
        }

        private static void MergePipelineDefinedNames(
            WorkbookPart sourcePart,
            WorkbookPart generatedPart)
        {
            DefinedNames generatedNames = generatedPart.Workbook.GetFirstChild<DefinedNames>();
            DefinedNames sourceNames = sourcePart.Workbook.GetFirstChild<DefinedNames>();
            var generatedPipelineNames = new HashSet<string>(
                (generatedNames?.Elements<DefinedName>() ??
                 Enumerable.Empty<DefinedName>())
                .Select(name => name.Name?.Value)
                .Where(IsPipelineDefinedName),
                StringComparer.Ordinal);
            if (sourceNames != null)
            {
                foreach (DefinedName stale in sourceNames.Elements<DefinedName>()
                             .Where(name => IsPipelineDefinedName(name.Name?.Value) &&
                                            !generatedPipelineNames.Contains(name.Name.Value))
                             .ToList())
                {
                    stale.Remove();
                }
            }

            if (generatedNames == null)
            {
                return;
            }

            if (sourceNames == null)
            {
                sourceNames = new DefinedNames();
                sourcePart.Workbook.Append(sourceNames);
            }

            foreach (DefinedName generatedName in generatedNames.Elements<DefinedName>())
            {
                if (string.IsNullOrEmpty(generatedName.Name?.Value))
                {
                    continue;
                }

                DefinedName sourceName = sourceNames.Elements<DefinedName>()
                    .FirstOrDefault(value =>
                        string.Equals(
                            DefinedNameKey(value),
                            DefinedNameKey(generatedName),
                            StringComparison.Ordinal));
                if (sourceName == null)
                {
                    sourceNames.Append((DefinedName)generatedName.CloneNode(true));
                }
                else
                {
                    sourceName.Text = generatedName.Text;
                    sourceName.LocalSheetId = generatedName.LocalSheetId;
                }
            }
        }

        private static bool IsPipelineDefinedName(string name)
        {
            return !string.IsNullOrEmpty(name) &&
                   PipelineDefinedNamePrefixes.Any(prefix =>
                       name.StartsWith(prefix, StringComparison.Ordinal));
        }

        private static string RangeReference(
            int firstColumn,
            uint firstRow,
            int lastColumn,
            uint lastRow)
        {
            return ColumnName(firstColumn) + firstRow.ToString(
                       System.Globalization.CultureInfo.InvariantCulture) +
                   ":" +
                   ColumnName(lastColumn) + lastRow.ToString(
                       System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string ColumnName(int column)
        {
            if (column <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(column));
            }

            string result = string.Empty;
            int current = column;
            while (current > 0)
            {
                current--;
                result = (char)('A' + current % 26) + result;
                current /= 26;
            }

            return result;
        }

        private static int ColumnOf(string reference)
        {
            if (string.IsNullOrEmpty(reference))
            {
                throw new InvalidDataException("Cell reference is missing.");
            }

            int column = 0;
            int index = 0;
            while (index < reference.Length && char.IsLetter(reference[index]))
            {
                char value = char.ToUpperInvariant(reference[index]);
                if (value < 'A' || value > 'Z')
                {
                    throw new InvalidDataException("Cell reference is invalid.");
                }

                column = checked(column * 26 + value - 'A' + 1);
                index++;
            }

            return column == 0
                ? throw new InvalidDataException("Cell reference is invalid.")
                : column;
        }

        private static void ParseRange(
            string reference,
            out int firstColumn,
            out uint firstRow,
            out int lastColumn,
            out uint lastRow)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                throw new InvalidDataException("Table range is missing.");
            }

            string[] cells = reference.Split(':');
            if (cells.Length != 2)
            {
                throw new InvalidDataException("Table range is invalid.");
            }

            firstColumn = ColumnOf(cells[0]);
            lastColumn = ColumnOf(cells[1]);
            firstRow = RowOf(cells[0]);
            lastRow = RowOf(cells[1]);
            if (firstColumn > lastColumn || firstRow > lastRow)
            {
                throw new InvalidDataException("Table range is invalid.");
            }
        }

        private static uint RowOf(string reference)
        {
            int index = 0;
            while (index < reference.Length && char.IsLetter(reference[index]))
            {
                index++;
            }

            if (index == reference.Length ||
                !uint.TryParse(reference.Substring(index), out uint row) ||
                row == 0U)
            {
                throw new InvalidDataException("Cell reference is invalid.");
            }

            return row;
        }
    }
}
