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
        private static uint EditableStyleForColumn(TableDefinition table, int columnIndex)
        {
            if (table.Parent != null && columnIndex == 0)
            {
                return EditableTextCellStyle;
            }

            int fieldIndex = columnIndex - (table.Parent == null ? 0 : 1);
            return EditableStyleForSchema(table.Fields[fieldIndex].Schema);
        }

        private static uint EditableStyleForSchema(ConfigSchemaNode schema)
        {
            if (schema.AuthoringVisibility == "inactive") return 0U;
            if (schema.InlineValueField != null) return EditableListCellStyle;
            return schema.Type == ConfigSchemaType.String
                ? EditableTextCellStyle
                : EditableCellStyle;
        }

        private static BooleanValue IsHiddenAuthoringColumn(TableDefinition table, int columnIndex)
        {
            string tableVisibility = TableVisibility(table);
            if (table.Parent != null && columnIndex == 0)
                return tableVisibility == null || tableVisibility == "basic" ? null : new BooleanValue(true);
            string visibility = table.Fields[columnIndex - (table.Parent == null ? 0 : 1)]
                .Schema.ResolveAuthoringVisibility(tableVisibility);
            return visibility == null ? null : new BooleanValue(visibility != "basic");
        }

        private static string TableVisibility(TableDefinition table)
        {
            return table.ArraySchema.ResolveAuthoringVisibility(table.Parent == null ? null : TableVisibility(table.Parent));
        }

        private static int FirstVisibleAuthoringColumn(TableDefinition table)
        {
            for (int index = 0; index < table.ColumnCount; index++)
                if (IsHiddenAuthoringColumn(table, index)?.Value != true) return index;
            return 0;
        }

        private static double SuggestedColumnWidth(TableDefinition table, int columnIndex)
        {
            bool parentColumn = table.Parent != null && columnIndex == 0;
            if (parentColumn)
            {
                return 28D;
            }

            FieldDefinition field = table.Fields[columnIndex - (table.Parent == null ? 0 : 1)];
            if (field.Schema.InlineValueField != null) return 40D;
            if (field.Schema.PrimaryKey)
            {
                return 28D;
            }

            if (field.Schema.Type == ConfigSchemaType.Boolean)
            {
                return 12D;
            }

            if (field.Schema.Type == ConfigSchemaType.Integer ||
                field.Schema.Type == ConfigSchemaType.Number)
            {
                return 15D;
            }

            if (field.Schema.EnumValues.Count != 0)
            {
                return 20D;
            }

            return string.IsNullOrEmpty(field.Schema.Description) ? 22D : 28D;
        }

        private static Row RowOf(uint rowIndex, params string[] values)
        {
            var row = new Row { RowIndex = rowIndex };
            for (int index = 0; index < values.Length; index++)
            {
                Cell cell = TextCell(values[index], 0);
                cell.CellReference = ColumnName(index + 1) +
                    rowIndex.ToString(CultureInfo.InvariantCulture);
                row.Append(cell);
            }

            return row;
        }

        private static Cell TextCell(string value, uint styleIndex)
        {
            return new Cell
            {
                DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text(value ?? string.Empty)),
                StyleIndex = styleIndex
            };
        }

        private static Cell NumberCell(int value, uint styleIndex)
        {
            return new Cell
            {
                DataType = CellValues.Number,
                CellValue = new CellValue(value.ToString(CultureInfo.InvariantCulture)),
                StyleIndex = styleIndex
            };
        }

        private static Cell FieldValueCell(ConfigSchemaNode schema, ConfigNode value, uint styleIndex)
        {
            return schema.InlineValueField == null ? ValueCell(value, styleIndex)
                : TextCell(InlineListCell.Format(schema, value), styleIndex);
        }

        private static Cell ValueCell(ConfigNode value, uint styleIndex)
        {
            switch (value.Kind)
            {
                case ConfigNodeKind.String:
                    string text = ((ConfigStringNode)value).Value;
                    if (text.Length == 0)
                    {
                        text = "@empty";
                    }
                    else if (text.StartsWith("@", StringComparison.Ordinal))
                    {
                        text = "@" + text;
                    }

                    return TextCell(text, styleIndex);
                case ConfigNodeKind.Boolean:
                    return new Cell
                    {
                        DataType = CellValues.Boolean,
                        CellValue = new CellValue(((ConfigBooleanNode)value).Value ? "1" : "0"),
                        StyleIndex = styleIndex
                    };
                case ConfigNodeKind.Integer:
                    return new Cell
                    {
                        DataType = CellValues.Number,
                        CellValue = new CellValue(
                            CanonicalNumberWriter.Write(((ConfigIntegerNode)value).Value)),
                        StyleIndex = styleIndex
                    };
                case ConfigNodeKind.Number:
                    var number = (ConfigNumberNode)value;
                    return new Cell
                    {
                        DataType = CellValues.Number,
                        CellValue = new CellValue(
                            number.NumberType == ConfigNumberType.Float32
                                ? CanonicalNumberWriter.Write(number.Float32Value)
                                : CanonicalNumberWriter.Write(number.Value)),
                        StyleIndex = styleIndex
                    };
                case ConfigNodeKind.Null:
                    return TextCell("@clear", styleIndex);
                default:
                    throw new NotSupportedException("Workbook cells only support scalar values.");
            }
        }

        private static IReadOnlyList<TableRow> FindRows(
            ConfigDocument document,
            TableDefinition table)
        {
            if (document == null)
            {
                return null;
            }

            if (table.Parent == null)
            {
                if (!document.Root.TryGetValue(table.RootPropertyName, out ConfigNode value))
                {
                    return Array.Empty<TableRow>();
                }

                ConfigArrayNode array = value as ConfigArrayNode ??
                                        throw new InvalidOperationException("Table property must be an array.");
                return array.Items.Select(node => new TableRow(
                    node as ConfigObjectNode ?? throw new InvalidOperationException("Table rows must be objects."),
                    null)).ToList();
            }

            var result = new List<TableRow>();
            foreach (TableRow parentRow in FindRows(document, table.Parent))
            {
                if (!parentRow.Value.TryGetValue(
                        table.Parent.PrimaryKeys[0].Name,
                        out ConfigNode parentKeyNode) ||
                    !(parentKeyNode is ConfigStringNode parentKey))
                {
                    throw new InvalidOperationException("Parent table row requires a string primary key.");
                }

                if (!parentRow.Value.TryGetValue(table.PropertyName, out ConfigNode childrenNode))
                {
                    continue;
                }

                ConfigArrayNode children = childrenNode as ConfigArrayNode ??
                                           throw new InvalidOperationException("Child table property must be an array.");
                foreach (ConfigNode child in children.Items)
                {
                    result.Add(new TableRow(
                        child as ConfigObjectNode ??
                        throw new InvalidOperationException("Child table rows must be objects."),
                        parentKey.Value));
                }
            }

            return result;
        }

        private static bool TryGetPath(
            ConfigObjectNode root,
            string path,
            out ConfigNode value)
        {
            ConfigNode current = root;
            foreach (string segment in path.Split('.'))
            {
                if (!(current is ConfigObjectNode objectNode) ||
                    !objectNode.TryGetValue(segment, out current))
                {
                    value = null;
                    return false;
                }
            }

            value = current;
            return true;
        }

        private static string CreateEmptySourceHash(IReadOnlyList<TableDefinition> tables)
        {
            var properties = new List<ConfigProperty>();
            foreach (TableDefinition table in tables.Where(value => value.Parent == null))
            {
                properties.Add(
                    new ConfigProperty(
                        table.RootPropertyName,
                        new ConfigArrayNode(Array.Empty<ConfigNode>())));
            }

            return ConfigHash.Sha256(
                CanonicalJsonWriter.WriteUtf8(new ConfigObjectNode(properties)));
        }

        private static string DescribeType(ConfigSchemaNode schema)
        {
            if (schema.IntegerType.HasValue)
            {
                return schema.IntegerType.Value == ConfigIntegerType.Int32 ? "int32" : "int64";
            }

            if (schema.NumberType.HasValue)
            {
                return schema.NumberType.Value == ConfigNumberType.Float32 ? "float32" : "float64";
            }

            return schema.Type.ToString().ToLowerInvariant();
        }

        private static string DescribeConstraint(ConfigSchemaNode schema)
        {
            if (schema.EnumValues.Count != 0)
            {
                return string.Join(", ", schema.EnumValues.Select(ScalarText));
            }

            return (schema.Minimum ?? schema.ExclusiveMinimum)?.ToString(CultureInfo.InvariantCulture) +
                   ".." +
                   (schema.Maximum ?? schema.ExclusiveMaximum)?.ToString(CultureInfo.InvariantCulture);
        }

        private static string ScalarText(ConfigNode node)
        {
            if (node is ConfigStringNode text)
            {
                return text.Value;
            }

            return CanonicalJsonWriter.WriteText(node).Trim();
        }

        private static string EnumRangeName(string sheet, string field)
        {
            string raw = "ZGS_ENUM_" + sheet + "_" + field;
            return new string(
                raw.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());
        }

        internal static string ColumnName(int column)
        {
            if (column <= 0)
                throw new ArgumentOutOfRangeException(nameof(column));

            // Even int.MaxValue fits in seven Excel letters (FXSHRXW).
            Span<char> letters = stackalloc char[7];
            int start = letters.Length;
            while (column > 0)
            {
                column--;
                letters[--start] = (char)('A' + column % 26);
                column /= 26;
            }

            return new string(letters.Slice(start));
        }

        private sealed class TableDefinition
        {
            public TableDefinition(
                string rootPropertyName,
                string propertyName,
                string sheetName,
                ConfigSchemaNode arraySchema,
                IReadOnlyList<FieldDefinition> fields,
                IReadOnlyList<FieldDefinition> primaryKeys,
                TableDefinition parent)
            {
                RootPropertyName = rootPropertyName;
                PropertyName = propertyName;
                SheetName = sheetName;
                ArraySchema = arraySchema;
                Fields = fields;
                PrimaryKeys = primaryKeys;
                Parent = parent;
            }

            public string RootPropertyName { get; }

            public string PropertyName { get; }

            public string SheetName { get; }

            public IReadOnlyList<FieldDefinition> Fields { get; }

            public ConfigSchemaNode ItemSchema => ArraySchema.Items;

            public ConfigSchemaNode ArraySchema { get; }

            public IReadOnlyList<FieldDefinition> PrimaryKeys { get; }

            public TableDefinition Parent { get; }

            public int FieldColumnOffset => Parent == null ? 1 : 2;

            public int ColumnCount => Fields.Count + (Parent == null ? 0 : 1);
        }

        private sealed class AuthoringSheetDefinition
        {
            public AuthoringSheetDefinition(string name, IReadOnlyList<TableDefinition> tables)
            {
                Name = name;
                Tables = tables;
            }

            public string Name { get; }
            public IReadOnlyList<TableDefinition> Tables { get; }
        }

        private sealed class GroupedTablePlacement
        {
            public GroupedTablePlacement(
                TableDefinition table,
                IReadOnlyList<string> displayHeaders,
                int firstColumnIndex,
                string lastColumn,
                uint lastDataRow,
                uint tableId)
            {
                Table = table;
                DisplayHeaders = displayHeaders;
                FirstColumnIndex = firstColumnIndex;
                LastColumn = lastColumn;
                LastDataRow = lastDataRow;
                TableId = tableId;
            }

            public TableDefinition Table { get; }
            public IReadOnlyList<string> DisplayHeaders { get; }
            public int FirstColumnIndex { get; }
            public string LastColumn { get; }
            public uint LastDataRow { get; }
            public uint TableId { get; }
        }

        private sealed class FieldDefinition
        {
            public FieldDefinition(string name, ConfigSchemaNode schema, bool required)
            {
                Name = name;
                Schema = schema;
                Required = required;
            }

            public string Name { get; }

            public ConfigSchemaNode Schema { get; }

            public bool Required { get; }
        }

        private sealed class TableRow
        {
            public TableRow(ConfigObjectNode value, string parentKey)
            {
                Value = value;
                ParentKey = parentKey;
            }

            public ConfigObjectNode Value { get; }

            public string ParentKey { get; }
        }
    }
}
