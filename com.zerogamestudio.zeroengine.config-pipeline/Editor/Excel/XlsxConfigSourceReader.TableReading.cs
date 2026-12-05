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
        private List<ReadRow> ReadTable(
            WorkbookPart workbookPart,
            WorksheetPart worksheetPart,
            TableDefinition table,
            TableLocation location,
            string configSetId,
            string workbookName,
            List<XlsxSourceMapEntry> sourceMap)
        {
            SheetData sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>() ??
                                   throw new XlsxConfigException(
                                       "XLSX_SHEET_DATA_MISSING",
                                       "Sheet '" + table.SheetName + "' has no data.",
                                       workbookName,
                                       location.WorksheetName,
                                       null,
                                       null);
            List<Row> rows = sheetData.Elements<Row>().ToList();
            Row machineHeader = rows.SingleOrDefault(
                row => row.RowIndex.HasValue && row.RowIndex.Value == location.HeaderRow - 1U);
            if (machineHeader == null)
            {
                throw new XlsxConfigException(
                    "XLSX_HEADER_MISSING",
                    "Sheet '" + table.SheetName + "' is missing machine/title rows.",
                    workbookName,
                    location.WorksheetName,
                    checked((int)(location.HeaderRow - 1U)),
                    null);
            }

            ValidateHeader(
                workbookPart,
                machineHeader,
                table,
                location.FirstColumnIndex,
                workbookName,
                location.WorksheetName);
            var readRows = new List<ReadRow>();
            foreach (Row row in rows.Where(
                         value => value.RowIndex.HasValue &&
                                  value.RowIndex.Value > location.HeaderRow &&
                                  value.RowIndex.Value <= location.LastRow))
            {
                if (row.RowIndex.Value > 1048576U)
                {
                    throw new XlsxConfigException(
                        "XLSX_CELL_REFERENCE_INVALID",
                        "Worksheet row exceeds the Excel row limit.",
                        workbookName,
                        location.WorksheetName,
                        null,
                        null);
                }

                int rowNumber = checked((int)row.RowIndex.Value);
                if (row.RowIndex.Value - location.HeaderRow > limits.MaximumRowsPerSheet)
                {
                    throw new XlsxConfigException(
                        "XLSX_ROW_LIMIT",
                        "Sheet '" + table.SheetName + "' exceeds the data-row limit.",
                        workbookName,
                        location.WorksheetName,
                        rowNumber,
                        null);
                }

                Dictionary<int, Cell> allCells = IndexCells(
                    row,
                    workbookName,
                    location.WorksheetName);
                Dictionary<int, Cell> cells = allCells
                    .Where(pair => pair.Key >= location.FirstColumnIndex &&
                                   pair.Key <= location.LastColumnIndex)
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                KeyValuePair<int, Cell> formulaCell = cells.FirstOrDefault(
                    pair => pair.Value.CellFormula != null);
                if (formulaCell.Value != null)
                {
                    throw new XlsxConfigException(
                        "XLSX_FORMULA_FORBIDDEN",
                        "Formulas are forbidden in data sheets.",
                        workbookName,
                        location.WorksheetName,
                        rowNumber,
                        formulaCell.Key);
                }

                if (location.LastColumnIndex - location.FirstColumnIndex + 1 != table.ColumnCount)
                {
                    throw new XlsxConfigException(
                        "XLSX_UNKNOWN_COLUMN",
                        "Sheet '" + table.SheetName + "' contains undeclared columns.",
                        workbookName,
                        location.WorksheetName,
                        rowNumber,
                        null);
                }

                var values = new Dictionary<FieldDefinition, ConfigNode>();
                var presentColumns = new List<int>();
                bool hasValue = false;
                string parentKey = null;
                if (table.Parent != null)
                {
                    cells.TryGetValue(location.FirstColumnIndex, out Cell parentCell);
                    string parentText = parentCell == null
                        ? string.Empty
                        : ReadCellText(
                            workbookPart,
                            parentCell,
                            workbookName,
                            location.WorksheetName,
                            rowNumber,
                            location.FirstColumnIndex);
                    if (!string.IsNullOrEmpty(parentText))
                    {
                        ConfigNode parsedParent = ParseCell(
                            table.Parent.PrimaryKeys[0].Schema,
                            parentCell,
                            parentText,
                            workbookName,
                            location.WorksheetName,
                            rowNumber,
                            location.FirstColumnIndex);
                        parentKey = ((ConfigStringNode)parsedParent).Value;
                        hasValue = true;
                    }
                }

                var identityValues = new string[table.PrimaryKeys.Count];
                for (int keyIndex = 0; keyIndex < table.PrimaryKeys.Count; keyIndex++)
                {
                    int keyColumn = location.FirstColumnIndex + table.Fields.ToList().IndexOf(table.PrimaryKeys[keyIndex]) + table.FieldColumnOffset - 1;
                    cells.TryGetValue(keyColumn, out Cell identityCell);
                    identityValues[keyIndex] = identityCell == null ? string.Empty : ReadCellText(workbookPart, identityCell);
                }
                string identity = CreatePrimaryKeyIdentity(identityValues);
                for (int columnIndex = 0; columnIndex < table.Fields.Count; columnIndex++)
                {
                    int physicalColumn = location.FirstColumnIndex + columnIndex +
                                         table.FieldColumnOffset - 1;
                    cells.TryGetValue(physicalColumn, out Cell cell);
                    string text = cell == null
                        ? string.Empty
                        : ReadCellText(
                            workbookPart,
                            cell,
                            workbookName,
                            location.WorksheetName,
                            rowNumber,
                            physicalColumn);
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    hasValue = true;
                    presentColumns.Add(columnIndex);
                    FieldDefinition field = table.Fields[columnIndex];
                    ConfigNode value = ParseCell(
                        field.Schema,
                        cell,
                        text,
                        workbookName,
                        location.WorksheetName,
                        rowNumber,
                        physicalColumn,
                        identity + "/" + field.Name);
                    values.Add(field, value);
                }

                if (hasValue)
                {
                    ConfigObjectNode objectNode = BuildObject(
                        table.ArraySchema.Items,
                        string.Empty,
                        table.Fields,
                        values);
                    IReadOnlyList<string> primaryKeyValues = ReadPrimaryKeyValues(table, objectNode, workbookName, location, rowNumber);

                    readRows.Add(
                        new ReadRow(
                            objectNode,
                            primaryKeyValues,
                            ReadOrderValue(
                                objectNode,
                                table.ArraySchema.OrderField,
                                workbookName,
                                location.WorksheetName,
                                rowNumber,
                                ResolveFieldColumn(table, location, table.ArraySchema.OrderField)),
                            checked((int)(row.RowIndex?.Value ?? (uint)(readRows.Count + 3))),
                            presentColumns,
                            parentKey,
                            location.FirstColumnIndex,
                            location.WorksheetName));
                }
            }

            readRows.Sort((left, right) =>
            {
                int order = Nullable.Compare(left.Order, right.Order);
                return order != 0
                    ? order
                    : ComparePrimaryKeyValues(left.PrimaryKeyValues, right.PrimaryKeyValues);
            });
            if (table.Parent != null && readRows.Any(row => string.IsNullOrEmpty(row.ParentKey)))
            {
                ReadRow missingParent = readRows.First(row => string.IsNullOrEmpty(row.ParentKey));
                throw new XlsxConfigException(
                    "XLSX_PARENT_KEY_MISSING",
                    "Every child-table row requires parent key '" + table.ArraySchema.ParentKey + "'.",
                    workbookName,
                    location.WorksheetName,
                    missingParent.SourceRow,
                    location.FirstColumnIndex);
            }

            return readRows;
        }

        private static ConfigObjectNode BuildObject(
            ConfigSchemaNode schema,
            string prefix,
            IReadOnlyList<FieldDefinition> fields,
            IReadOnlyDictionary<FieldDefinition, ConfigNode> values)
        {
            var properties = new List<ConfigProperty>();
            foreach (ConfigSchemaProperty property in schema.Properties)
            {
                string path = string.IsNullOrEmpty(prefix)
                    ? property.Name
                    : prefix + "." + property.Name;
                if (property.Schema.Type == ConfigSchemaType.Object)
                {
                    ConfigObjectNode child = BuildObject(property.Schema, path, fields, values);
                    if (child.Properties.Count != 0)
                    {
                        properties.Add(new ConfigProperty(property.Name, child));
                    }
                }
                else if (property.Schema.Type != ConfigSchemaType.Array || property.Schema.InlineValueField != null)
                {
                    FieldDefinition field = fields.Single(value => value.Name == path);
                    if (values.TryGetValue(field, out ConfigNode node))
                    {
                        properties.Add(new ConfigProperty(property.Name, node));
                    }
                    else if (property.Schema.InlineValueField != null)
                        properties.Add(new ConfigProperty(property.Name, new ConfigArrayNode(Array.Empty<ConfigNode>())));
                }
            }

            return new ConfigObjectNode(properties);
        }

        private static void AttachChildRows(
            TableDefinition child,
            IReadOnlyDictionary<TableDefinition, List<ReadRow>> rowsByTable,
            string workbookName)
        {
            List<ReadRow> parents = rowsByTable[child.Parent];
            var parentsById = new Dictionary<string, ReadRow>(StringComparer.Ordinal);
            foreach (ReadRow parent in parents)
            {
                if (parentsById.ContainsKey(parent.PrimaryKey))
                {
                    throw new XlsxConfigException(
                        "XLSX_PRIMARY_KEY_DUPLICATE",
                        "Duplicate primary key '" + parent.PrimaryKey + "'.",
                        workbookName,
                        parent.WorksheetName,
                        parent.SourceRow,
                        parent.FirstColumnIndex +
                        child.Parent.Fields.ToList().IndexOf(child.Parent.PrimaryKeys[0]) +
                        child.Parent.FieldColumnOffset - 1);
                }

                parentsById.Add(parent.PrimaryKey, parent);
            }

            foreach (IGrouping<string, ReadRow> group in rowsByTable[child]
                         .GroupBy(row => row.ParentKey, StringComparer.Ordinal))
            {
                if (!parentsById.TryGetValue(group.Key, out ReadRow parent))
                {
                    ReadRow danglingChild = group.First();
                    throw new XlsxConfigException(
                        "XLSX_PARENT_KEY_DANGLING",
                        "Child table references missing parent '" + group.Key + "'.",
                        workbookName,
                        danglingChild.WorksheetName,
                        danglingChild.SourceRow,
                        danglingChild.FirstColumnIndex);
                }

                List<ReadRow> children = group.ToList();
                parent.ChildRows.Add(child, children);
                parent.Value = AddChildProperty(parent.Value, child, children);
            }

            foreach (ReadRow parent in parents.Where(value => !value.ChildRows.ContainsKey(child)))
            {
                parent.ChildRows.Add(child, new List<ReadRow>());
                parent.Value = AddChildProperty(parent.Value, child, Array.Empty<ReadRow>());
            }
        }

        private static ConfigObjectNode AddChildProperty(
            ConfigObjectNode parent,
            TableDefinition child,
            IEnumerable<ReadRow> rows)
        {
            var properties = new List<ConfigProperty>();
            foreach (ConfigSchemaProperty schemaProperty in child.Parent.ArraySchema.Items.Properties)
            {
                if (schemaProperty.Name == child.PropertyName)
                {
                    properties.Add(new ConfigProperty(
                        child.PropertyName,
                        new ConfigArrayNode(rows.Select(row => row.Value))));
                }
                else if (parent.TryGetValue(schemaProperty.Name, out ConfigNode value))
                {
                    properties.Add(new ConfigProperty(schemaProperty.Name, value));
                }
            }

            return new ConfigObjectNode(properties);
        }

        private static void AddSourceMap(
            TableDefinition table,
            IReadOnlyList<ReadRow> rows,
            string arrayPath,
            string workbookName,
            List<XlsxSourceMapEntry> sourceMap)
        {
            for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                ReadRow row = rows[rowIndex];
                string rowPath = arrayPath + "/" + rowIndex;
                foreach (int columnIndex in row.PresentColumns)
                {
                    sourceMap.Add(new XlsxSourceMapEntry(
                        rowPath + "/" + table.Fields[columnIndex].PointerPath,
                        workbookName,
                        row.WorksheetName,
                        row.SourceRow,
                        row.FirstColumnIndex + columnIndex + table.FieldColumnOffset - 1));
                }

                foreach (KeyValuePair<TableDefinition, List<ReadRow>> child in row.ChildRows)
                {
                    AddSourceMap(
                        child.Key,
                        child.Value,
                        rowPath + "/" + EscapePointer(child.Key.PropertyName),
                        workbookName,
                        sourceMap);
                }
            }
        }

        private static void ValidateHeader(
            WorkbookPart workbookPart,
            Row machineHeader,
            TableDefinition table,
            int firstColumnIndex,
            string workbookName,
            string worksheetName)
        {
            int? rowNumber = machineHeader.RowIndex.HasValue
                ? checked((int)machineHeader.RowIndex.Value)
                : (int?)null;
            Dictionary<int, Cell> cells = IndexCells(
                machineHeader,
                workbookName,
                worksheetName);
            Dictionary<int, Cell> tableCells = cells
                .Where(pair => pair.Key >= firstColumnIndex &&
                               pair.Key < firstColumnIndex + table.ColumnCount)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            if (tableCells.Count != table.ColumnCount)
            {
                throw new XlsxConfigException(
                    "XLSX_HEADER_COUNT",
                    "Machine header column count does not match the Schema.",
                    workbookName,
                    worksheetName,
                    rowNumber,
                    null);
            }

            for (int index = 0; index < table.ColumnCount; index++)
            {
                if (!tableCells.TryGetValue(firstColumnIndex + index, out Cell cell))
                {
                    throw new XlsxConfigException(
                        "XLSX_HEADER_COUNT",
                        "Machine header contains a missing column.",
                        workbookName,
                        worksheetName,
                        rowNumber,
                        firstColumnIndex + index);
                }

                string actual = ReadCellText(
                    workbookPart,
                    cell,
                    workbookName,
                    worksheetName,
                    rowNumber,
                    firstColumnIndex + index);
                string expected = table.Parent != null && index == 0
                    ? table.ArraySchema.ParentKey
                    : table.Fields[index - (table.Parent == null ? 0 : 1)].Name;
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    throw new XlsxConfigException(
                        "XLSX_HEADER_TAMPERED",
                        "Machine header does not match the Schema at column " + (index + 1) + ".",
                        workbookName,
                        worksheetName,
                        rowNumber,
                        firstColumnIndex + index);
                }
            }
        }
    }
}
