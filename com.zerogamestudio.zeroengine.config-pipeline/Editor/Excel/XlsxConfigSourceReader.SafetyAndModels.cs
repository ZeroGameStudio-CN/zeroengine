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
        private static void RejectUnsafeParts(
            SpreadsheetDocument workbook,
            bool allowMacros,
            string workbookName)
        {
            WorkbookPart workbookPart = workbook.WorkbookPart;
            if (!allowMacros && workbookPart.VbaProjectPart != null)
            {
                throw new XlsxConfigException(
                    "XLSX_MACRO_FORBIDDEN",
                    "Macro-enabled workbooks are forbidden.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            if (workbookPart.ExternalWorkbookParts.Any() ||
                workbookPart.ExternalRelationships.Any() ||
                workbookPart.WorksheetParts.Any(part => part.ExternalRelationships.Any()))
            {
                throw new XlsxConfigException(
                    "XLSX_EXTERNAL_LINK_FORBIDDEN",
                    "External workbook relationships are forbidden.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            RejectUnsafeAutomationParts(workbook, workbookName);

            foreach (WorksheetPart worksheetPart in workbookPart.WorksheetParts)
            {
                string worksheetName = FindSheetName(workbookPart, worksheetPart);
                ValidateRowCellReferences(
                    worksheetPart,
                    workbookName,
                    worksheetName);
                bool containsTableFormula = worksheetPart.TableDefinitionParts.Any(
                    part => part.Table != null &&
                            (part.Table.Descendants<CalculatedColumnFormula>().Any() ||
                             part.Table.Descendants<TotalsRowFormula>().Any()));
                if (containsTableFormula)
                {
                    throw new XlsxConfigException(
                        "XLSX_FORMULA_FORBIDDEN",
                        "Workbook formulas are forbidden.",
                        workbookName,
                        worksheetName,
                        null,
                        null);
                }

                foreach (Cell formulaCell in worksheetPart.Worksheet
                             .Descendants<Cell>()
                             .Where(cell => cell.CellFormula != null))
                {
                    GetCellPosition(formulaCell, out int? row, out int? column);
                    throw new XlsxConfigException(
                        "XLSX_FORMULA_FORBIDDEN",
                        "Workbook formulas are forbidden.",
                        workbookName,
                        worksheetName,
                        row,
                        column);
                }
            }
        }

        private static void ValidateRowCellReferences(
            WorksheetPart worksheetPart,
            string workbookName,
            string worksheetName)
        {
            foreach (Row row in worksheetPart.Worksheet.Descendants<Row>())
            {
                if (row.RowIndex == null || !row.RowIndex.HasValue)
                {
                    throw new XlsxConfigException(
                        "XLSX_ROW_INDEX_MISSING",
                        "Every worksheet row requires an explicit RowIndex.",
                        workbookName,
                        worksheetName,
                        null,
                        null);
                }

                if (row.RowIndex.Value > 1048576U)
                {
                    throw new XlsxConfigException(
                        "XLSX_CELL_REFERENCE_INVALID",
                        "Worksheet row exceeds the Excel row limit.",
                        workbookName,
                        worksheetName,
                        null,
                        null);
                }

                int rowNumber = checked((int)row.RowIndex.Value);
                foreach (Cell cell in row.Elements<Cell>())
                {
                    ValidateCellReferenceRow(
                        cell,
                        row.RowIndex.Value,
                        workbookName,
                        worksheetName,
                        rowNumber);
                }
            }
        }

        private static void RejectUnsafeAutomationParts(
            SpreadsheetDocument workbook,
            string workbookName)
        {
            var visited = new HashSet<OpenXmlPart>();
            var pending = new Stack<OpenXmlPart>();
            RejectForbiddenRelationships(workbook, pending, workbookName);
            while (pending.Count != 0)
            {
                OpenXmlPart part = pending.Pop();
                if (!visited.Add(part))
                {
                    continue;
                }

                if (IsForbiddenAutomationPart(part))
                {
                    ThrowUnsafePart(workbookName);
                }

                RejectForbiddenRelationships(part, pending, workbookName);
            }
        }

        private static void RejectForbiddenRelationships(
            OpenXmlPartContainer container,
            Stack<OpenXmlPart> pending,
            string workbookName)
        {
            if (container.ExternalRelationships.Any(relationship =>
                    ForbiddenAutomationRelationshipTypes.Contains(relationship.RelationshipType)) ||
                container.DataPartReferenceRelationships.Any(relationship =>
                    ForbiddenAutomationRelationshipTypes.Contains(relationship.RelationshipType)))
            {
                ThrowUnsafePart(workbookName);
            }

            foreach (IdPartPair child in container.Parts)
            {
                if (ForbiddenAutomationRelationshipTypes.Contains(
                        child.OpenXmlPart.RelationshipType))
                {
                    ThrowUnsafePart(workbookName);
                }

                pending.Push(child.OpenXmlPart);
            }
        }

        private static bool IsForbiddenAutomationPart(OpenXmlPart part)
        {
            return part is ConnectionsPart ||
                   part is QueryTablePart ||
                   part is ExternalWorkbookPart ||
                   part is EmbeddedObjectPart ||
                   part is EmbeddedPackagePart ||
                   part is EmbeddedControlPersistencePart ||
                   part is EmbeddedControlPersistenceBinaryDataPart ||
                   part is CustomDataPart ||
                   part is CustomDataPropertiesPart;
        }

        private static void ThrowUnsafePart(string workbookName)
        {
            throw new XlsxConfigException(
                "XLSX_UNSAFE_PART_FORBIDDEN",
                "Workbook contains a forbidden embedded, ActiveX, external-data, or query part.",
                workbookName,
                null,
                null,
                null);
        }

        private static string FindSheetName(
            WorkbookPart workbookPart,
            WorksheetPart worksheetPart)
        {
            string relationshipId = workbookPart.GetIdOfPart(worksheetPart);
            Sheets sheets = workbookPart.Workbook.Sheets;
            Sheet sheet = sheets?.Elements<Sheet>()
                .FirstOrDefault(value =>
                    string.Equals(value.Id?.Value, relationshipId, StringComparison.Ordinal));
            return sheet?.Name?.Value;
        }

        private static void GetCellPosition(
            Cell cell,
            out int? row,
            out int? column)
        {
            row = null;
            column = null;
            Row containingRow = cell.Ancestors<Row>().FirstOrDefault();
            uint? containingRowIndex = containingRow?.RowIndex?.Value;
            if (containingRowIndex.HasValue && containingRowIndex.Value <= int.MaxValue)
            {
                row = checked((int)containingRowIndex.Value);
            }

            try
            {
                ParseCoordinate(
                    cell.CellReference?.Value,
                    out int parsedColumn,
                    out uint parsedRow);
                column = parsedColumn;
                if (parsedRow <= int.MaxValue)
                {
                    row = checked((int)parsedRow);
                }
            }
            catch (XlsxConfigException)
            {
                // Preserve the coordinates that are independently known from
                // the row container; never fabricate a column for bad input.
            }
        }

        internal static void ValidateAuthoringFormat(
            SpreadsheetDocument workbook,
            bool macroEnabled,
            string workbookName)
        {
            WorkbookPart workbookPart = workbook.WorkbookPart;
            if (!macroEnabled &&
                (workbook.DocumentType == SpreadsheetDocumentType.MacroEnabledWorkbook ||
                 workbookPart?.VbaProjectPart != null))
            {
                throw new XlsxConfigException(
                    "XLSX_MACRO_FORBIDDEN",
                    "Macro-enabled workbooks are forbidden.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            SpreadsheetDocumentType expected = macroEnabled
                ? SpreadsheetDocumentType.MacroEnabledWorkbook
                : SpreadsheetDocumentType.Workbook;
            if (workbook.DocumentType != expected)
            {
                throw new XlsxConfigException(
                    "XLSX_AUTHORING_FORMAT_MISMATCH",
                    "Workbook package type does not match the configured authoring format.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            if (workbookPart?.VbaProjectPart == null)
            {
                return;
            }

            using (Stream stream = workbookPart.VbaProjectPart.GetStream(
                       FileMode.Open,
                       FileAccess.Read))
            {
                VbaCompoundFileValidator.Validate(stream, workbookName);
            }
        }

        internal static void ValidateSafeAuthoringPackage(
            SpreadsheetDocument workbook,
            bool macroEnabled,
            string workbookName)
        {
            ValidateAuthoringFormat(workbook, macroEnabled, workbookName);
            RejectUnsafeParts(workbook, macroEnabled, workbookName);
            ValidateWorkbookTableIds(workbook, workbookName);
        }

        internal static void ValidateWorkbookTableIds(
            SpreadsheetDocument workbook,
            string workbookName)
        {
            WorkbookPart workbookPart = workbook.WorkbookPart;
            if (workbookPart == null)
            {
                throw new XlsxConfigException(
                    "XLSX_WORKBOOK_MISSING",
                    "Workbook part is missing.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            var ids = new HashSet<uint>();
            foreach (WorksheetPart worksheetPart in workbookPart.WorksheetParts)
            {
                string worksheetName = FindSheetName(workbookPart, worksheetPart);
                foreach (TableDefinitionPart tablePart in
                         worksheetPart.TableDefinitionParts)
                {
                    uint id = tablePart.Table?.Id?.Value ?? 0U;
                    if (id == 0U || !ids.Add(id))
                    {
                        throw new XlsxConfigException(
                            "XLSX_TABLE_ID_INVALID",
                            "Excel Table.Id values must be non-zero and unique " +
                            "across the workbook.",
                            workbookName,
                            worksheetName,
                            null,
                            null);
                    }
                }
            }
        }

        private void EnforceExpandedLimit(WorkbookPart workbookPart)
        {
            long total = 0;
            var visited = new HashSet<OpenXmlPart>();
            var pending = new Stack<OpenXmlPart>();
            pending.Push(workbookPart);
            while (pending.Count != 0)
            {
                OpenXmlPart part = pending.Pop();
                if (!visited.Add(part))
                {
                    continue;
                }

                using (Stream stream = part.GetStream(FileMode.Open, FileAccess.Read))
                {
                    total += stream.Length;
                }

                if (total > limits.MaximumExpandedBytes)
                {
                    throw new XlsxConfigException(
                        "XLSX_EXPANDED_LIMIT",
                        "Workbook exceeds the expanded-size limit.");
                }

                foreach (IdPartPair child in part.Parts)
                {
                    pending.Push(child.OpenXmlPart);
                }
            }
        }

        private static Sheet FindSheet(WorkbookPart workbookPart, string name)
        {
            return workbookPart.Workbook.Sheets.Elements<Sheet>()
                .Single(sheet => string.Equals(sheet.Name.Value, name, StringComparison.Ordinal));
        }

        private static void RequireMetadata(
            IReadOnlyDictionary<string, string> metadata,
            string key,
            string expected)
        {
            if (!metadata.TryGetValue(key, out string actual) ||
                !string.Equals(expected, actual, StringComparison.Ordinal))
            {
                throw new XlsxConfigException(
                    "XLSX_META_MISMATCH",
                    "Workbook metadata '" + key + "' does not match the selected configuration.");
            }
        }

        private static int? ResolveFieldColumn(
            TableDefinition table,
            TableLocation location,
            string fieldName)
        {
            if (string.IsNullOrEmpty(fieldName))
            {
                return null;
            }

            int fieldIndex = table.Fields.ToList().FindIndex(field => field.Name == fieldName);
            return fieldIndex < 0
                ? (int?)null
                : location.FirstColumnIndex + fieldIndex + table.FieldColumnOffset - 1;
        }

        private static long? ReadOrderValue(
            ConfigObjectNode row,
            string orderField,
            string workbookName,
            string worksheetName,
            int sourceRow,
            int? column)
        {
            if (string.IsNullOrEmpty(orderField))
            {
                return null;
            }

            if (!row.TryGetValue(orderField, out ConfigNode value) ||
                !(value is ConfigIntegerNode integer))
            {
                throw new XlsxConfigException(
                    "XLSX_ORDER_FIELD_INVALID",
                    "Declared order field '" + orderField + "' must contain an integer.",
                    workbookName,
                    worksheetName,
                    sourceRow,
                    column);
            }

            return integer.Value;
        }

        private static IReadOnlyList<string> ReadPrimaryKeyValues(
            TableDefinition table,
            ConfigObjectNode row,
            string workbookName,
            TableLocation location,
            int rowNumber)
        {
            var values = new string[table.PrimaryKeys.Count];
            for (int index = 0; index < table.PrimaryKeys.Count; index++)
            {
                FieldDefinition primaryKey = table.PrimaryKeys[index];
                if (!row.TryGetValue(primaryKey.Name, out ConfigNode keyNode) ||
                    !(keyNode is ConfigStringNode key))
                {
                    throw new XlsxConfigException(
                        "XLSX_PRIMARY_KEY_MISSING",
                        "Every non-empty row requires primary key component '" +
                        primaryKey.Name + "'.",
                        workbookName,
                        location.WorksheetName,
                        rowNumber,
                        ResolveFieldColumn(table, location, primaryKey.Name));
                }

                values[index] = key.Value;
            }

            return values;
        }

        private static int ComparePrimaryKeyValues(
            IReadOnlyList<string> left,
            IReadOnlyList<string> right)
        {
            int count = Math.Min(left.Count, right.Count);
            for (int index = 0; index < count; index++)
            {
                int comparison = string.CompareOrdinal(left[index], right[index]);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return left.Count.CompareTo(right.Count);
        }

        private static string CreatePrimaryKeyIdentity(IReadOnlyList<string> values)
        {
            if (values.Count == 1)
            {
                return values[0];
            }

            return string.Concat(values.Select(value =>
                value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value));
        }

        private static string EscapePointer(string value)
        {
            return value.Replace("~", "~0").Replace("/", "~1");
        }

        private static string TableVisibility(TableDefinition table)
        {
            return table.ArraySchema.ResolveAuthoringVisibility(table.Parent == null ? null : TableVisibility(table.Parent));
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

            public ConfigSchemaNode ArraySchema { get; }

            public IReadOnlyList<FieldDefinition> Fields { get; }

            public IReadOnlyList<FieldDefinition> PrimaryKeys { get; }

            public TableDefinition Parent { get; }

            public int Depth => Parent == null ? 0 : Parent.Depth + 1;

            public int FieldColumnOffset => Parent == null ? 1 : 2;

            public int ColumnCount => Fields.Count + (Parent == null ? 0 : 1);
        }

        private sealed class TableLocation
        {
            public TableLocation(
                WorksheetPart worksheetPart,
                string worksheetName,
                int firstColumnIndex,
                int lastColumnIndex,
                uint headerRow,
                uint lastRow)
            {
                WorksheetPart = worksheetPart;
                WorksheetName = worksheetName;
                FirstColumnIndex = firstColumnIndex;
                LastColumnIndex = lastColumnIndex;
                HeaderRow = headerRow;
                LastRow = lastRow;
            }

            public WorksheetPart WorksheetPart { get; }
            public string WorksheetName { get; }
            public int FirstColumnIndex { get; }
            public int LastColumnIndex { get; }
            public uint HeaderRow { get; }
            public uint LastRow { get; }
        }

        private sealed class FieldDefinition
        {
            public FieldDefinition(string name, ConfigSchemaNode schema)
            {
                Name = name;
                Schema = schema;
            }

            public string Name { get; }

            public ConfigSchemaNode Schema { get; }

            public string PointerPath => string.Join(
                "/",
                Name.Split('.').Select(EscapePointer));
        }

        private sealed class ReadRow
        {
            public ReadRow(
                ConfigObjectNode value,
                IReadOnlyList<string> primaryKeyValues,
                long? order,
                int sourceRow,
                IReadOnlyList<int> presentColumns,
                string parentKey,
                int firstColumnIndex,
                string worksheetName = null)
            {
                Value = value;
                PrimaryKeyValues = primaryKeyValues;
                PrimaryKey = CreatePrimaryKeyIdentity(primaryKeyValues);
                Order = order;
                SourceRow = sourceRow;
                PresentColumns = presentColumns;
                ParentKey = parentKey;
                FirstColumnIndex = firstColumnIndex;
                WorksheetName = worksheetName;
                ChildRows = new Dictionary<TableDefinition, List<ReadRow>>();
            }

            public ConfigObjectNode Value { get; set; }

            public string PrimaryKey { get; }

            public IReadOnlyList<string> PrimaryKeyValues { get; }

            public long? Order { get; }

            public int SourceRow { get; }

            public IReadOnlyList<int> PresentColumns { get; }

            public string ParentKey { get; }

            public int FirstColumnIndex { get; }

            public string WorksheetName { get; }

            public Dictionary<TableDefinition, List<ReadRow>> ChildRows { get; }
        }
    }
}
