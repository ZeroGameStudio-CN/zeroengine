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
        private static void AddDataSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            TableDefinition table,
            IReadOnlyList<TableRow> rows,
            bool selected,
            uint tableId,
            bool macroEnabled,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            uint machineHeaderRowIndex = macroEnabled ? 2U : 1U;
            uint titleHeaderRowIndex = machineHeaderRowIndex + 1U;
            uint firstDataRowIndex = titleHeaderRowIndex + 1U;
            var sheetViews = new SheetViews(
                new SheetView(
                    new Pane
                    {
                        VerticalSplit = titleHeaderRowIndex,
                        TopLeftCell = "A" + firstDataRowIndex.ToString(CultureInfo.InvariantCulture),
                        ActivePane = PaneValues.BottomLeft,
                        State = PaneStateValues.Frozen
                    })
                {
                    WorkbookViewId = 0U,
                    TabSelected = selected,
                    ShowGridLines = false,
                    ZoomScale = 90U,
                    ZoomScaleNormal = 100U
                });
            var columns = new Columns();
            for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
            {
                columns.Append(new Column
                {
                    Min = (uint)columnIndex + 1U,
                    Max = (uint)columnIndex + 1U,
                    Style = EditableStyleForColumn(table, columnIndex),
                    Hidden = IsHiddenAuthoringColumn(table, columnIndex),
                    Width = SuggestedColumnWidth(table, columnIndex),
                    CustomWidth = true
                });
            }

            var sheetData = new SheetData();
            if (macroEnabled)
            {
                AddAuthoringActionRow(workbookPart, sheetData, table.SheetName, columns);
            }

            var machineHeader = new Row { RowIndex = machineHeaderRowIndex, Hidden = true };
            var titleHeader = new Row
            {
                RowIndex = titleHeaderRowIndex,
                Height = 28D,
                CustomHeight = true
            };
            var displayHeaders = new List<string>();
            var usedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
            {
                bool parentColumn = table.Parent != null && columnIndex == 0;
                FieldDefinition field = parentColumn
                    ? null
                    : table.Fields[columnIndex - (table.Parent == null ? 0 : 1)];
                string fieldName = parentColumn ? table.ArraySchema.ParentKey : field.Name;
                string fieldTitle = parentColumn ? table.ArraySchema.ParentKey : field.Schema.Title ?? field.Name;
                if (parentColumn)
                {
                    fieldTitle += ParentKeyHeaderSuffix;
                }
                else if (field.Schema.AuthoringOnly)
                {
                    fieldTitle += AuthoringOnlyHeaderSuffix;
                }

                if (parentColumn || field.Required)
                {
                    fieldTitle = "＊ " + fieldTitle;
                }

                Cell machineCell = TextCell(fieldName, 0);
                machineCell.CellReference = ColumnName(columnIndex + 1) +
                                            machineHeaderRowIndex.ToString(CultureInfo.InvariantCulture);
                machineHeader.Append(machineCell);
                if (columnIndex == 0)
                {
                    fieldTitle = "← 配置目录 ｜ " + fieldTitle;
                }

                fieldTitle = UniqueDisplayHeader(fieldTitle, fieldName, usedHeaders);
                displayHeaders.Add(fieldTitle);
                Cell titleCell = TextCell(
                    fieldTitle,
                    columnIndex == 0 ? BusinessHeaderLinkStyle : BusinessHeaderStyle);
                titleCell.CellReference = ColumnName(columnIndex + 1) +
                                          titleHeaderRowIndex.ToString(CultureInfo.InvariantCulture);
                titleHeader.Append(titleCell);
            }

            sheetData.Append(machineHeader);
            sheetData.Append(titleHeader);
            uint rowIndex = firstDataRowIndex;
            if (rows != null)
            {
                foreach (TableRow tableRow in rows)
                {
                    var row = new Row { RowIndex = rowIndex++ };
                    if (table.Parent != null)
                    {
                        Cell parentCell = TextCell(tableRow.ParentKey, EditableTextCellStyle);
                        parentCell.CellReference = "A" + (rowIndex - 1).ToString(CultureInfo.InvariantCulture);
                        row.Append(parentCell);
                    }

                    for (int fieldIndex = 0; fieldIndex < table.Fields.Count; fieldIndex++)
                    {
                        FieldDefinition field = table.Fields[fieldIndex];
                        uint styleIndex = EditableStyleForSchema(field.Schema);
                        Cell cell = TryGetPath(tableRow.Value, field.Name, out ConfigNode value)
                                 ? FieldValueCell(field.Schema, value, styleIndex)
                                 : new Cell { StyleIndex = styleIndex };
                        cell.CellReference =
                            ColumnName(fieldIndex + table.FieldColumnOffset) +
                            (rowIndex - 1).ToString(CultureInfo.InvariantCulture);
                        row.Append(cell);
                    }

                    sheetData.Append(row);
                }
            }

            if (rowIndex == firstDataRowIndex)
            {
                var blankAuthoringRow = new Row { RowIndex = rowIndex++ };
                for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
                {
                    blankAuthoringRow.Append(new Cell
                    {
                        CellReference = ColumnName(columnIndex + 1) +
                                        firstDataRowIndex.ToString(CultureInfo.InvariantCulture),
                        StyleIndex = EditableStyleForColumn(table, columnIndex)
                    });
                }

                sheetData.Append(blankAuthoringRow);
            }

            string lastColumn = ColumnName(table.ColumnCount);
            uint lastDataRow = rowIndex - 1U;
            var worksheet = new Worksheet(sheetViews, columns, sheetData);
            var validations = new DataValidations();
            for (int index = 0; index < table.Fields.Count; index++)
            {
                FieldDefinition field = table.Fields[index];
                DataValidation validation = CreateFieldValidation(
                    table,
                    field,
                    index,
                    1,
                    firstDataRowIndex);
                if (validation == null)
                {
                    continue;
                }

                validations.Append(validation);
            }

            if (validations.HasChildren)
            {
                validations.Count = (uint)validations.ChildElements.Count;
                worksheet.Append(validations);
            }

            if (macroEnabled)
            {
                worksheet.InsertAfter(AuthoringSheetProtection(), sheetData);
            }

            worksheet.Append(
                new Hyperlinks(
                    new Hyperlink
                    {
                        Reference = "A" + titleHeaderRowIndex.ToString(CultureInfo.InvariantCulture),
                        Location = "'" + NavigationSheetName + "'!A1",
                        Display = "← 配置目录"
                    }));
            AddBusinessTable(
                worksheetPart,
                worksheet,
                table,
                displayHeaders,
                1,
                lastColumn,
                lastDataRow,
                tableId,
                titleHeaderRowIndex);

            worksheetPart.Worksheet = worksheet;
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = table.SheetName,
                State = TableVisibility(table) == "inactive" ? SheetStateValues.Hidden : SheetStateValues.Visible
            });
        }

        private static void AddGroupedDataSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            AuthoringSheetDefinition authoringSheet,
            IReadOnlyList<TableDefinition> allTables,
            ConfigDocument document,
            bool selected,
            bool macroEnabled,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            uint machineHeaderRowIndex = macroEnabled ? 2U : 1U;
            uint titleHeaderRowIndex = machineHeaderRowIndex + 1U;
            uint firstDataRowIndex = titleHeaderRowIndex + 1U;
            var sheetViews = new SheetViews(
                new SheetView(
                    new Pane
                    {
                        VerticalSplit = titleHeaderRowIndex,
                        TopLeftCell = "A" + firstDataRowIndex.ToString(CultureInfo.InvariantCulture),
                        ActivePane = PaneValues.BottomLeft,
                        State = PaneStateValues.Frozen
                    })
                {
                    WorkbookViewId = 0U,
                    TabSelected = selected,
                    ShowGridLines = false,
                    ZoomScale = 90U,
                    ZoomScaleNormal = 100U
                });
            var columns = new Columns();
            var rowsByIndex = new SortedDictionary<uint, Row>();
            var validations = new DataValidations();
            var tablePlacements = new List<GroupedTablePlacement>();
            int firstColumnIndex = 1;
            foreach (TableDefinition table in authoringSheet.Tables)
            {
                if (firstColumnIndex + table.ColumnCount - 1 > 16384)
                {
                    throw new InvalidOperationException(
                        "Authoring Sheet exceeds the XLSX column limit: " + authoringSheet.Name);
                }

                for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
                {
                    uint physicalColumn = (uint)(firstColumnIndex + columnIndex);
                    columns.Append(new Column
                    {
                        Min = physicalColumn,
                        Max = physicalColumn,
                        Style = EditableStyleForColumn(table, columnIndex),
                        Hidden = IsHiddenAuthoringColumn(table, columnIndex),
                        Width = SuggestedColumnWidth(table, columnIndex),
                        CustomWidth = true
                    });
                }

                Row machineHeader = GetOrCreateRow(rowsByIndex, machineHeaderRowIndex, true);
                Row titleHeader = GetOrCreateRow(rowsByIndex, titleHeaderRowIndex, false);
                titleHeader.Height = 28D;
                titleHeader.CustomHeight = true;
                var displayHeaders = new List<string>();
                var usedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
                {
                    bool parentColumn = table.Parent != null && columnIndex == 0;
                    FieldDefinition field = parentColumn
                        ? null
                        : table.Fields[columnIndex - (table.Parent == null ? 0 : 1)];
                    string fieldName = parentColumn ? table.ArraySchema.ParentKey : field.Name;
                    string fieldTitle = parentColumn ? table.ArraySchema.ParentKey : field.Schema.Title ?? field.Name;
                    if (parentColumn)
                    {
                        fieldTitle += ParentKeyHeaderSuffix;
                    }
                    else if (field.Schema.AuthoringOnly)
                    {
                        fieldTitle += AuthoringOnlyHeaderSuffix;
                    }

                    if (parentColumn || field.Required)
                    {
                        fieldTitle = "＊ " + fieldTitle;
                    }

                    int physicalColumn = firstColumnIndex + columnIndex;
                    Cell machineCell = TextCell(fieldName, 0);
                    machineCell.CellReference = ColumnName(physicalColumn) +
                                                machineHeaderRowIndex.ToString(CultureInfo.InvariantCulture);
                    machineHeader.Append(machineCell);
                    if (columnIndex == FirstVisibleAuthoringColumn(table))
                    {
                        string sectionTitle = table.ArraySchema.Title ?? table.SheetName;
                        fieldTitle = sectionTitle + " ｜ " + fieldTitle;
                    }

                    fieldTitle = UniqueDisplayHeader(fieldTitle, fieldName, usedHeaders);
                    displayHeaders.Add(fieldTitle);
                    Cell titleCell = TextCell(fieldTitle, BusinessHeaderStyle);
                    titleCell.CellReference = ColumnName(physicalColumn) +
                                              titleHeaderRowIndex.ToString(CultureInfo.InvariantCulture);
                    titleHeader.Append(titleCell);
                }

                uint rowIndex = firstDataRowIndex;
                IReadOnlyList<TableRow> tableRows = FindRows(document, table);
                if (tableRows != null)
                {
                    foreach (TableRow tableRow in tableRows)
                    {
                        Row row = GetOrCreateRow(rowsByIndex, rowIndex, false);
                        if (table.Parent != null)
                        {
                            Cell parentCell = TextCell(tableRow.ParentKey, EditableTextCellStyle);
                            parentCell.CellReference = ColumnName(firstColumnIndex) +
                                                       rowIndex.ToString(CultureInfo.InvariantCulture);
                            row.Append(parentCell);
                        }

                        for (int fieldIndex = 0; fieldIndex < table.Fields.Count; fieldIndex++)
                        {
                            FieldDefinition field = table.Fields[fieldIndex];
                            uint styleIndex = EditableStyleForSchema(field.Schema);
                            Cell cell = TryGetPath(tableRow.Value, field.Name, out ConfigNode value)
                                ? FieldValueCell(field.Schema, value, styleIndex)
                                : new Cell { StyleIndex = styleIndex };
                            cell.CellReference = ColumnName(
                                                     firstColumnIndex + fieldIndex +
                                                     (table.Parent == null ? 0 : 1)) +
                                                 rowIndex.ToString(CultureInfo.InvariantCulture);
                            row.Append(cell);
                        }

                        rowIndex++;
                    }
                }

                if (rowIndex == firstDataRowIndex)
                {
                    Row blankAuthoringRow = GetOrCreateRow(rowsByIndex, rowIndex++, false);
                    for (int columnIndex = 0; columnIndex < table.ColumnCount; columnIndex++)
                    {
                        blankAuthoringRow.Append(new Cell
                        {
                            CellReference = ColumnName(firstColumnIndex + columnIndex) +
                                            firstDataRowIndex.ToString(CultureInfo.InvariantCulture),
                            StyleIndex = EditableStyleForColumn(table, columnIndex)
                        });
                    }
                }

                for (int fieldIndex = 0; fieldIndex < table.Fields.Count; fieldIndex++)
                {
                    DataValidation validation = CreateFieldValidation(
                        table,
                        table.Fields[fieldIndex],
                        fieldIndex,
                        firstColumnIndex,
                        firstDataRowIndex);
                    if (validation != null)
                    {
                        validations.Append(validation);
                    }
                }

                tablePlacements.Add(new GroupedTablePlacement(
                    table,
                    displayHeaders,
                    firstColumnIndex,
                    ColumnName(firstColumnIndex + table.ColumnCount - 1),
                    rowIndex - 1U,
                    (uint)allTables.ToList().IndexOf(table) + 1U));
                firstColumnIndex += table.ColumnCount + 1;
            }

            if (macroEnabled)
                AddAuthoringActionRow(workbookPart, rowsByIndex, authoringSheet.Name, columns);

            var sheetData = new SheetData();
            foreach (Row row in rowsByIndex.Values)
            {
                sheetData.Append(row);
            }

            var worksheet = new Worksheet(sheetViews, columns, sheetData);
            if (macroEnabled)
            {
                worksheet.Append(AuthoringSheetProtection());
            }
            if (validations.HasChildren)
            {
                validations.Count = (uint)validations.ChildElements.Count;
                worksheet.Append(validations);
            }

            foreach (GroupedTablePlacement placement in tablePlacements)
            {
                AddBusinessTable(
                    worksheetPart,
                    worksheet,
                    placement.Table,
                    placement.DisplayHeaders,
                    placement.FirstColumnIndex,
                    placement.LastColumn,
                    placement.LastDataRow,
                    placement.TableId,
                    titleHeaderRowIndex);
            }

            worksheetPart.Worksheet = worksheet;
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = authoringSheet.Name,
                State = authoringSheet.Tables.All(table => TableVisibility(table) == "inactive")
                    ? SheetStateValues.Hidden : SheetStateValues.Visible
            });
        }

        private static void AddAuthoringActionRow(
            WorkbookPart workbookPart,
            SheetData sheetData,
            string sheetName,
            Columns columns)
        {
            var row = new Row
            {
                RowIndex = 1U,
                Height = 24D,
                CustomHeight = true
            };
            PopulateAuthoringActionRow(workbookPart, row, sheetName, columns);
            sheetData.Append(row);
        }

        private static void AddAuthoringActionRow(
            WorkbookPart workbookPart,
            IDictionary<uint, Row> rows,
            string sheetName,
            Columns columns)
        {
            Row row = GetOrCreateRow(rows, 1U, false);
            row.Height = 24D;
            row.CustomHeight = true;
            PopulateAuthoringActionRow(workbookPart, row, sheetName, columns);
        }

        private static void PopulateAuthoringActionRow(
            WorkbookPart workbookPart,
            Row row,
            string sheetName,
            Columns columns)
        {
            string token = DefinedNameToken(sheetName);
            int physicalColumn = 0;
            for (int index = 0; index < AuthoringActionLabels.Length; index++)
            {
                Column column;
                do
                {
                    physicalColumn++;
                    if (physicalColumn > 16384)
                        throw new InvalidOperationException("No visible columns remain for authoring actions.");
                    column = columns.Elements<Column>().FirstOrDefault(value =>
                        value.Min.Value <= physicalColumn && value.Max.Value >= physicalColumn);
                } while (column?.Hidden?.Value == true);
                string reference = ColumnName(physicalColumn) + "1";
                Cell cell = TextCell(AuthoringActionLabels[index], NavigationHeaderStyle);
                cell.CellReference = reference;
                row.Append(cell);
                AddPipelineDefinedName(
                    workbookPart,
                    "ZGS_ACTION_" + token + "_" + AuthoringActionKeys[index],
                    "'" + sheetName.Replace("'", "''") + "'!$" +
                    ColumnName(physicalColumn) + "$1");
            }
        }

        private static SheetProtection AuthoringSheetProtection()
        {
            return new SheetProtection
            {
                Sheet = true,
                Objects = true,
                Scenarios = true,
                DeleteRows = true,
                DeleteColumns = true,
                InsertRows = true,
                InsertColumns = true,
                FormatRows = true,
                FormatColumns = true,
                FormatCells = true,
                Sort = false,
                AutoFilter = false,
                SelectLockedCells = false,
                SelectUnlockedCells = false
            };
        }
    }
}
