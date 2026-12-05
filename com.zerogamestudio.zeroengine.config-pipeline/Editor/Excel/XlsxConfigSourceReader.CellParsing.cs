using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    public sealed partial class XlsxConfigSourceReader
    {
        private static ConfigNode ParseCell(
            ConfigSchemaNode schema,
            Cell cell,
            string text,
            string workbookName = null,
            string worksheetName = null,
            int? row = null,
            int? column = null,
            string inlineIdentity = null)
        {
            if (string.Equals(text, "@clear", StringComparison.Ordinal))
            {
                if (!schema.Nullable)
                {
                    throw new XlsxConfigException(
                        "XLSX_CLEAR_NOT_NULLABLE",
                        "@clear requires x-zgs-nullable:true.");
                }

                return ConfigNullNode.Instance;
            }

            if (schema.InlineValueField != null)
            {
                // Numeric-looking IDs and large integers must not be rounded by Excel.
                if (cell.DataType == null || (cell.DataType.Value != CellValues.SharedString &&
                    cell.DataType.Value != CellValues.InlineString && cell.DataType.Value != CellValues.String))
                    throw new XlsxConfigException("XLSX_STRING_CELL_REQUIRED", "List fields require an explicit text cell.",
                        workbookName, worksheetName, row, column);
                try
                {
                    var payload = schema.Items.Properties.Single(property => property.Name == schema.InlineValueField);
                    var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                    var records = new List<ConfigNode>();
                    foreach (string token in InlineListCell.Split(text))
                    {
                        var tokenCell = new Cell { DataType = CellValues.InlineString };
                        ConfigNode value = ParseCell(payload.Schema, tokenCell, token, workbookName, worksheetName, row, column);
                        string canonical = CanonicalJsonWriter.WriteText(value);
                        occurrences.TryGetValue(canonical, out int occurrence);
                        occurrences[canonical] = occurrence + 1;
                        string key = "inline-" + ConfigHash.Sha256(System.Text.Encoding.UTF8.GetBytes(
                            inlineIdentity + "\n" + canonical + "\n" + occurrence.ToString(CultureInfo.InvariantCulture)));
                        records.Add(new ConfigObjectNode(schema.Items.Properties.Select(property => new ConfigProperty(
                            property.Name, property.Name == schema.InlineValueField ? value :
                            property.Schema.PrimaryKey ? (ConfigNode)new ConfigStringNode(key) : new ConfigIntegerNode(records.Count)))));
                    }
                    return new ConfigArrayNode(records);
                }
                catch (FormatException exception)
                {
                    throw new XlsxConfigException("XLSX_INLINE_LIST_INVALID", exception.Message,
                        workbookName, worksheetName, row, column);
                }
            }
            switch (schema.Type)
            {
                case ConfigSchemaType.String:
                    if (cell.DataType == null ||
                        (cell.DataType.Value != CellValues.SharedString &&
                         cell.DataType.Value != CellValues.InlineString &&
                         cell.DataType.Value != CellValues.String))
                    {
                        throw new XlsxConfigException(
                            "XLSX_STRING_CELL_REQUIRED",
                            "String fields require an explicit string cell.",
                            workbookName,
                            worksheetName,
                            row,
                            column);
                    }

                    if (string.Equals(text, "@empty", StringComparison.Ordinal))
                    {
                        return new ConfigStringNode(string.Empty);
                    }

                    if (text.StartsWith("@@", StringComparison.Ordinal))
                    {
                        return new ConfigStringNode(text.Substring(1));
                    }

                    if (text.StartsWith("@", StringComparison.Ordinal))
                    {
                        throw new XlsxConfigException(
                            "XLSX_STRING_TOKEN_UNESCAPED",
                            "String literals beginning with @ must escape it as @@.");
                    }

                    return new ConfigStringNode(text);
                case ConfigSchemaType.Boolean:
                    if (string.Equals(text, "1", StringComparison.Ordinal) ||
                        string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ConfigBooleanNode(true);
                    }

                    if (string.Equals(text, "0", StringComparison.Ordinal) ||
                        string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        return new ConfigBooleanNode(false);
                    }

                    throw new XlsxConfigException(
                        "XLSX_BOOLEAN_INVALID",
                        "Boolean cells must be true/false or 1/0.",
                        workbookName,
                        worksheetName,
                        row,
                        column);
                case ConfigSchemaType.Integer:
                    if (!long.TryParse(
                            text,
                            NumberStyles.AllowLeadingSign,
                            CultureInfo.InvariantCulture,
                            out long integer))
                    {
                        throw new XlsxConfigException(
                            "XLSX_INTEGER_INVALID",
                            "Integer cell is invalid.",
                            workbookName,
                            worksheetName,
                            row,
                            column);
                    }

                    return new ConfigIntegerNode(integer);
                case ConfigSchemaType.Number:
                    if (!double.TryParse(
                            text,
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double number) ||
                        double.IsNaN(number) ||
                        double.IsInfinity(number))
                    {
                        throw new XlsxConfigException(
                            "XLSX_NUMBER_INVALID",
                            "Number cell is invalid or non-finite.",
                            workbookName,
                            worksheetName,
                            row,
                            column);
                    }

                    return schema.NumberType == ConfigNumberType.Float32
                        ? new ConfigNumberNode((float)number)
                        : new ConfigNumberNode(number);
                default:
                    throw new XlsxConfigException(
                        "XLSX_CELL_TYPE_UNSUPPORTED",
                        "Workbook cells only support scalar fields.",
                        workbookName,
                        worksheetName,
                        row,
                        column);
            }
        }

        private static string ReadCellText(
            WorkbookPart workbookPart,
            Cell cell,
            string workbookName = null,
            string worksheetName = null,
            int? row = null,
            int? column = null)
        {
            if (cell.DataType != null &&
                cell.DataType.Value == CellValues.SharedString)
            {
                SharedStringTable sharedStrings =
                    workbookPart.SharedStringTablePart?.SharedStringTable;
                if (!int.TryParse(cell.CellValue?.Text, out int index) ||
                    index < 0 ||
                    sharedStrings == null)
                {
                    throw new XlsxConfigException(
                        "XLSX_SHARED_STRING_INVALID",
                        "Shared string reference is invalid.",
                        workbookName,
                        worksheetName,
                        row,
                        column);
                }

                SharedStringItem item = sharedStrings
                    .Elements<SharedStringItem>()
                    .ElementAtOrDefault(index);
                if (item == null)
                {
                    throw new XlsxConfigException(
                        "XLSX_SHARED_STRING_INVALID",
                        "Shared string reference is invalid.",
                        workbookName,
                        worksheetName,
                        row,
                        column);
                }

                return item.InnerText;
            }

            if (cell.DataType != null &&
                cell.DataType.Value == CellValues.InlineString)
            {
                return cell.InlineString?.InnerText ?? string.Empty;
            }

            return cell.CellValue?.Text ?? cell.InnerText ?? string.Empty;
        }

        private static Dictionary<int, Cell> IndexCells(
            Row row,
            string workbookName = null,
            string worksheetName = null)
        {
            if (!row.RowIndex.HasValue)
            {
                throw new XlsxConfigException(
                    "XLSX_ROW_INDEX_MISSING",
                    "Every worksheet row requires an explicit RowIndex.",
                    workbookName,
                    worksheetName,
                    null,
                    null);
            }

            var cells = new Dictionary<int, Cell>();
            int rowNumber = checked((int)row.RowIndex.Value);
            foreach (Cell cell in row.Elements<Cell>())
            {
                int column = ValidateCellReferenceRow(
                    cell,
                    row.RowIndex.Value,
                    workbookName,
                    worksheetName,
                    rowNumber);
                if (cells.ContainsKey(column))
                {
                    throw new XlsxConfigException(
                        "XLSX_CELL_REFERENCE_DUPLICATE",
                        "Row contains duplicate cell references.",
                        workbookName,
                        worksheetName,
                        rowNumber,
                        column);
                }

                cells.Add(column, cell);
            }

            return cells;
        }

        private static int ValidateCellReferenceRow(
            Cell cell,
            uint expectedRow,
            string workbookName,
            string worksheetName,
            int rowNumber)
        {
            string reference = cell.CellReference?.Value;
            int column = ParseColumn(
                reference,
                workbookName,
                worksheetName,
                rowNumber);
            if (column > 16384)
            {
                throw new XlsxConfigException(
                    "XLSX_CELL_REFERENCE_INVALID",
                    "Cell reference exceeds the Excel column limit.",
                    workbookName,
                    worksheetName,
                    rowNumber,
                    column);
            }

            int split = 0;
            while (split < reference.Length && char.IsLetter(reference[split]))
            {
                split++;
            }

            if (split == reference.Length ||
                !uint.TryParse(
                    reference.Substring(split),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out uint referencedRow) ||
                referencedRow == 0U)
            {
                throw new XlsxConfigException(
                    "XLSX_CELL_REFERENCE_INVALID",
                    "Cell reference is invalid.",
                    workbookName,
                    worksheetName,
                    rowNumber,
                    column);
            }

            if (referencedRow != expectedRow)
            {
                throw new XlsxConfigException(
                    "XLSX_CELL_ROW_MISMATCH",
                    "Cell reference row does not match its parent RowIndex.",
                    workbookName,
                    worksheetName,
                    rowNumber,
                    column);
            }

            return column;
        }

        private static int ParseColumn(
            string reference,
            string workbookName = null,
            string worksheetName = null,
            int? row = null)
        {
            if (string.IsNullOrEmpty(reference))
            {
                throw new XlsxConfigException(
                    "XLSX_CELL_REFERENCE_INVALID",
                    "Cell reference is invalid.",
                    workbookName,
                    worksheetName,
                    row,
                    null);
            }

            int column = 0;
            int index = 0;
            try
            {
                while (index < reference.Length && char.IsLetter(reference[index]))
                {
                    char value = char.ToUpperInvariant(reference[index]);
                    if (value < 'A' || value > 'Z')
                    {
                        break;
                    }

                    column = checked(column * 26 + value - 'A' + 1);
                    index++;
                }
            }
            catch (OverflowException)
            {
                column = 0;
            }

            if (column == 0)
            {
                throw new XlsxConfigException(
                    "XLSX_CELL_REFERENCE_INVALID",
                    "Cell reference is invalid.",
                    workbookName,
                    worksheetName,
                    row,
                    null);
            }

            return column;
        }
    }
}
