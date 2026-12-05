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
        private static void AddStyles(WorkbookPart workbookPart)
        {
            WorkbookStylesPart stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>("rIdStyles");
            stylesPart.Stylesheet = new Stylesheet(
                new Fonts(
                    new Font(),
                    new Font(
                        new Bold(),
                        new FontSize { Val = 16D },
                        new Color { Rgb = "FFFFFFFF" }),
                    new Font(
                        new Bold(),
                        new Color { Rgb = "FFFFFFFF" }),
                    new Font(
                        new Underline(),
                        new Color { Rgb = "FF0563C1" }),
                    new Font(new Color { Rgb = "FF666666" }),
                    new Font(
                        new Underline(),
                        new Color { Rgb = "FFFFFFFF" }))
                {
                    Count = 6
                },
                new Fills(
                    new Fill(new PatternFill { PatternType = PatternValues.None }),
                    new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                    SolidFill("FF1F4E78"),
                    SolidFill("FF5B9BD5"))
                {
                    Count = 4
                },
                new Borders(
                    new Border(),
                    new Border(
                        new LeftBorder
                        {
                            Style = BorderStyleValues.Thin,
                            Color = new Color { Rgb = "FFD9E2F3" }
                        },
                        new RightBorder
                        {
                            Style = BorderStyleValues.Thin,
                            Color = new Color { Rgb = "FFD9E2F3" }
                        },
                        new TopBorder
                        {
                            Style = BorderStyleValues.Thin,
                            Color = new Color { Rgb = "FFD9E2F3" }
                        },
                        new BottomBorder
                        {
                            Style = BorderStyleValues.Thin,
                            Color = new Color { Rgb = "FFD9E2F3" }
                        },
                        new DiagonalBorder()))
                {
                    Count = 2
                },
                new CellStyleFormats(new CellFormat()) { Count = 1 },
                new CellFormats(
                    new CellFormat(),
                    new CellFormat
                    {
                        ApplyProtection = true,
                        Protection = new Protection { Locked = false }
                    },
                    new CellFormat
                    {
                        FontId = 1,
                        FillId = 2,
                        ApplyFont = true,
                        ApplyFill = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Vertical = VerticalAlignmentValues.Center
                        }
                    },
                    new CellFormat
                    {
                        FontId = 4,
                        ApplyFont = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Vertical = VerticalAlignmentValues.Center
                        }
                    },
                    new CellFormat
                    {
                        FontId = 2,
                        FillId = 3,
                        BorderId = 1,
                        ApplyFont = true,
                        ApplyFill = true,
                        ApplyBorder = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Horizontal = HorizontalAlignmentValues.Center,
                            Vertical = VerticalAlignmentValues.Center
                        }
                    },
                    new CellFormat
                    {
                        FontId = 3,
                        BorderId = 1,
                        ApplyFont = true,
                        ApplyBorder = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Vertical = VerticalAlignmentValues.Center
                        }
                    },
                    new CellFormat
                    {
                        BorderId = 1,
                        ApplyBorder = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Vertical = VerticalAlignmentValues.Center,
                            WrapText = true
                        }
                    },
                    new CellFormat
                    {
                        FontId = 2,
                        FillId = 2,
                        BorderId = 1,
                        ApplyFont = true,
                        ApplyFill = true,
                        ApplyBorder = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Horizontal = HorizontalAlignmentValues.Center,
                            Vertical = VerticalAlignmentValues.Center,
                            WrapText = true
                        }
                    },
                    new CellFormat
                    {
                        FontId = 5,
                        FillId = 2,
                        BorderId = 1,
                        ApplyFont = true,
                        ApplyFill = true,
                        ApplyBorder = true,
                        ApplyAlignment = true,
                        Alignment = new Alignment
                        {
                            Horizontal = HorizontalAlignmentValues.Left,
                            Vertical = VerticalAlignmentValues.Center,
                            WrapText = true
                        }
                    },
                    new CellFormat
                    {
                        NumberFormatId = 49U,
                        ApplyNumberFormat = true,
                        ApplyProtection = true,
                        Protection = new Protection { Locked = false }
                    },
                    new CellFormat
                    {
                        NumberFormatId = 49U,
                        ApplyNumberFormat = true,
                        ApplyProtection = true,
                        Protection = new Protection { Locked = false },
                        ApplyAlignment = true,
                        Alignment = new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Center }
                    })
                {
                    Count = 11
                },
                new CellStyles(
                    new CellStyle
                    {
                        Name = "Normal",
                        FormatId = 0,
                        BuiltinId = 0
                    })
                {
                    Count = 1
                },
                new DifferentialFormats { Count = 0 },
                new TableStyles
                {
                    Count = 0,
                    DefaultTableStyle = "TableStyleMedium2",
                    DefaultPivotStyle = "PivotStyleLight16"
                });
            stylesPart.Stylesheet.Save();
        }

        private static Fill SolidFill(string color)
        {
            return new Fill(
                new PatternFill(
                    new ForegroundColor { Rgb = color },
                    new BackgroundColor { Indexed = 64U })
                {
                    PatternType = PatternValues.Solid
                });
        }

        private static void AddSchemaSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            ConfigSchema schema,
            IReadOnlyList<TableDefinition> tables,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            var sheetData = new SheetData();
            worksheetPart.Worksheet = new Worksheet(sheetData);
            uint rowIndex = 1U;
            sheetData.Append(RowOf(
                rowIndex++,
                "Sheet",
                "Field",
                "Title",
                "Type",
                "Required",
                "Default",
                "Range/Enum",
                "Reference",
                "Unit",
                "Description"));
            foreach (TableDefinition table in tables)
            {
                foreach (FieldDefinition field in table.Fields)
                {
                    ConfigSchemaNode fieldSchema = field.Schema;
                    sheetData.Append(RowOf(
                        rowIndex++,
                        table.SheetName,
                        field.Name,
                        fieldSchema.Title ?? field.Name,
                        DescribeType(fieldSchema),
                        field.Required ? "yes" : "no",
                        fieldSchema.DefaultValue == null
                            ? string.Empty
                            : CanonicalJsonWriter.WriteText(fieldSchema.DefaultValue).Trim(),
                        DescribeConstraint(fieldSchema),
                        fieldSchema.ReferencePath ?? string.Empty,
                        fieldSchema.Unit ?? string.Empty,
                        fieldSchema.Description ?? string.Empty));
                }
            }

            worksheetPart.Worksheet.Append(new SheetProtection
            {
                Sheet = true,
                Objects = true,
                Scenarios = true
            });
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = "_zgs_schema",
                State = SheetStateValues.VeryHidden
            });
        }

        private static void AddMetaSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            ConfigSchema schema,
            string configSetId,
            string workbookBaseHash,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            worksheetPart.Worksheet = new Worksheet(
                new SheetData(
                    RowOf(1U, "toolFormatVersion", WorkbookFormatVersion.ToString(CultureInfo.InvariantCulture)),
                    RowOf(2U, "schemaId", schema.SchemaId),
                    RowOf(3U, "schemaVersion", schema.SchemaVersion.ToString(CultureInfo.InvariantCulture)),
                    RowOf(4U, "schemaHash", schema.SchemaHash),
                    RowOf(5U, "configSetId", configSetId),
                    RowOf(6U, "workbookBaseHash", workbookBaseHash)),
                new SheetProtection
                {
                    Sheet = true,
                    Objects = true,
                    Scenarios = true
                });
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = "_zgs_meta",
                State = SheetStateValues.VeryHidden
            });
        }

        private static void AddEnumSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            IReadOnlyList<TableDefinition> tables,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            var sheetData = new SheetData();
            worksheetPart.Worksheet = new Worksheet(sheetData);
            uint rowIndex = 1U;
            var definedNames = new DefinedNames();
            foreach (TableDefinition table in tables)
            {
                foreach (FieldDefinition field in table.Fields)
                {
                    if (field.Schema.EnumValues.Count == 0)
                    {
                        continue;
                    }

                    uint firstRow = rowIndex;
                    foreach (ConfigNode enumValue in field.Schema.EnumValues)
                    {
                        sheetData.Append(RowOf(rowIndex, ScalarText(enumValue)));
                        rowIndex++;
                    }

                    string rangeName = EnumRangeName(table.SheetName, field.Name);
                    definedNames.Append(new DefinedName
                    {
                        Name = rangeName,
                        Text = "'_zgs_lists'!$A$" +
                               firstRow.ToString(CultureInfo.InvariantCulture) +
                               ":$A$" +
                               (rowIndex - 1U).ToString(CultureInfo.InvariantCulture)
                    });
                }
            }

            if (definedNames.HasChildren)
            {
                workbookPart.Workbook.Append(definedNames);
            }

            worksheetPart.Worksheet.Append(new SheetProtection
            {
                Sheet = true,
                Objects = true,
                Scenarios = true
            });
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = "_zgs_lists",
                State = SheetStateValues.VeryHidden
            });
        }

        private static void AddNavigationSheet(
            WorkbookPart workbookPart,
            Sheets sheets,
            IReadOnlyList<TableDefinition> tables,
            ref uint sheetId)
        {
            WorksheetPart worksheetPart = AddWorksheetPart(workbookPart, sheetId);
            var sheetViews = new SheetViews(
                new SheetView(
                    new Pane
                    {
                        VerticalSplit = 4D,
                        TopLeftCell = "A5",
                        ActivePane = PaneValues.BottomLeft,
                        State = PaneStateValues.Frozen
                    })
                {
                    WorkbookViewId = 0U,
                    ShowGridLines = false,
                    TabSelected = true,
                    ZoomScale = 95U,
                    ZoomScaleNormal = 100U
                });
            var columns = new Columns(
                new Column { Min = 1, Max = 1, Width = 24, CustomWidth = true },
                new Column { Min = 2, Max = 2, Width = 28, CustomWidth = true },
                new Column { Min = 3, Max = 3, Width = 56, CustomWidth = true },
                new Column { Min = 4, Max = 4, Width = 12, CustomWidth = true });
            var sheetData = new SheetData();

            var titleRow = new Row
            {
                RowIndex = 1U,
                Height = 30D,
                CustomHeight = true
            };
            Cell titleCell = TextCell("配置目录", NavigationTitleStyle);
            titleCell.CellReference = "A1";
            titleRow.Append(titleCell);
            sheetData.Append(titleRow);

            var subtitleRow = new Row
            {
                RowIndex = 2U,
                Height = 24D,
                CustomHeight = true
            };
            Cell subtitleCell = TextCell(
                "点击 Sheet 名称进入配置；保存后回 Unity 执行 Check / Plan / Apply。",
                NavigationSubtitleStyle);
            subtitleCell.CellReference = "A2";
            subtitleRow.Append(subtitleCell);
            sheetData.Append(subtitleRow);

            var legendRow = new Row
            {
                RowIndex = 3U,
                Height = 24D,
                CustomHeight = true
            };
            Cell legendCell = TextCell(
                "说明：标注“仅策划，不导出”或“关联键，不导出”的列不会进入运行时 JSON / DTO。",
                NavigationSubtitleStyle);
            legendCell.CellReference = "A3";
            legendRow.Append(legendCell);
            sheetData.Append(legendRow);

            var headerRow = new Row
            {
                RowIndex = 4U,
                Height = 22D,
                CustomHeight = true
            };
            string[] headers = { "配置模块", "Sheet", "说明", "字段数" };
            for (int columnIndex = 0; columnIndex < headers.Length; columnIndex++)
            {
                Cell cell = TextCell(headers[columnIndex], NavigationHeaderStyle);
                cell.CellReference = ColumnName(columnIndex + 1) + "4";
                headerRow.Append(cell);
            }

            sheetData.Append(headerRow);
            var hyperlinks = new Hyperlinks();
            var navigationTables = tables.Where(table => TableVisibility(table) != "inactive").ToList();
            for (int tableIndex = 0; tableIndex < navigationTables.Count; tableIndex++)
            {
                TableDefinition table = navigationTables[tableIndex];
                uint rowIndex = (uint)tableIndex + 5U;
                var row = new Row
                {
                    RowIndex = rowIndex,
                    Height = 21D,
                    CustomHeight = true
                };
                Cell moduleCell = TextCell(
                    table.ArraySchema.Title ?? table.PropertyName,
                    NavigationBodyStyle);
                moduleCell.CellReference = "A" + rowIndex.ToString(CultureInfo.InvariantCulture);
                row.Append(moduleCell);
                Cell sheetCell = TextCell(table.SheetName, NavigationLinkStyle);
                sheetCell.CellReference = "B" + rowIndex.ToString(CultureInfo.InvariantCulture);
                row.Append(sheetCell);
                Cell descriptionCell = TextCell(
                    table.ArraySchema.Description ?? string.Empty,
                    NavigationBodyStyle);
                descriptionCell.CellReference = "C" + rowIndex.ToString(CultureInfo.InvariantCulture);
                row.Append(descriptionCell);
                Cell fieldCountCell = NumberCell(table.ColumnCount, NavigationBodyStyle);
                fieldCountCell.CellReference = "D" + rowIndex.ToString(CultureInfo.InvariantCulture);
                row.Append(fieldCountCell);
                sheetData.Append(row);
                hyperlinks.Append(new Hyperlink
                {
                    Reference = sheetCell.CellReference,
                    Location = "'" + table.SheetName.Replace("'", "''") + "'!A2",
                    Display = table.SheetName
                });
            }

            var worksheet = new Worksheet(sheetViews, columns, sheetData);
            worksheet.Append(new SheetProtection
            {
                Sheet = true,
                Objects = true,
                Scenarios = true,
                Sort = false,
                AutoFilter = false
            });
            uint lastDirectoryRow = (uint)Math.Max(4, tables.Count + 4);
            worksheet.Append(new AutoFilter
            {
                Reference = "A4:D" + lastDirectoryRow.ToString(CultureInfo.InvariantCulture)
            });
            worksheet.Append(
                new MergeCells(
                    new MergeCell { Reference = "A1:D1" },
                    new MergeCell { Reference = "A2:D2" },
                    new MergeCell { Reference = "A3:D3" })
                {
                    Count = 3U
                });
            if (hyperlinks.HasChildren) worksheet.Append(hyperlinks);
            worksheetPart.Worksheet = worksheet;
            worksheetPart.Worksheet.Save();
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = NavigationSheetName,
                State = SheetStateValues.Visible
            });
        }

        private static bool IsReservedSheetName(string sheetName)
        {
            return string.Equals(sheetName, "_zgs_schema", StringComparison.Ordinal) ||
                   string.Equals(sheetName, "_zgs_meta", StringComparison.Ordinal) ||
                   string.Equals(sheetName, "_zgs_lists", StringComparison.Ordinal) ||
                   string.Equals(sheetName, NavigationSheetName, StringComparison.Ordinal);
        }
    }
}
