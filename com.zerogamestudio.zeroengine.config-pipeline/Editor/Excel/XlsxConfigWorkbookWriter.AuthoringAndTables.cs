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
        private static void AddAuthoringMetadata(
            WorkbookPart workbookPart,
            IReadOnlyList<TableDefinition> tables,
            bool macroEnabled,
            IReadOnlyDictionary<string, IReadOnlyList<string>> protectedRecordIds)
        {
            if (!macroEnabled)
            {
                return;
            }

            AddConstantDefinedName(workbookPart, "ZGS_META_VERSION", "1");
            for (int tableIndex = 0; tableIndex < tables.Count; tableIndex++)
            {
                TableDefinition table = tables[tableIndex];
                uint tableId = (uint)tableIndex + 1U;
                string physicalName = BusinessTableName(table.SheetName, tableId);
                string parentPhysicalName = string.Empty;
                if (table.Parent != null)
                {
                    int parentIndex = tables.ToList().IndexOf(table.Parent);
                    parentPhysicalName = BusinessTableName(
                        table.Parent.SheetName,
                        (uint)parentIndex + 1U);
                }

                AddConstantDefinedName(
                    workbookPart,
                    "ZGS_META_TABLE_" + tableId.ToString(CultureInfo.InvariantCulture),
                    string.Join("\t", new[]
                    {
                        physicalName,
                        table.RootPropertyName,
                        table.PropertyName,
                        table.SheetName,
                        table.PrimaryKeys[0].Name,
                        parentPhysicalName,
                        table.ArraySchema.ParentKey ?? string.Empty,
                        table.ArraySchema.OrderField ?? string.Empty,
                        TableVisibility(table) ?? string.Empty,
                        table.ArraySchema.Title ?? table.PropertyName
                    }));

                if (table.Parent != null)
                    AddConstantDefinedName(workbookPart,
                        "ZGS_META_FIELD_" + tableId.ToString(CultureInfo.InvariantCulture) + "_parent",
                        string.Join("\t", new[] { physicalName, table.ArraySchema.ParentKey, string.Empty,
                            "1", "1", TableVisibility(table) ?? string.Empty }));
                for (int fieldIndex = 0; fieldIndex < table.Fields.Count; fieldIndex++)
                {
                    FieldDefinition field = table.Fields[fieldIndex];
                    AddConstantDefinedName(
                        workbookPart,
                        "ZGS_META_FIELD_" + tableId.ToString(CultureInfo.InvariantCulture) + "_" +
                        (fieldIndex + 1).ToString(CultureInfo.InvariantCulture),
                        string.Join("\t", new[]
                        {
                            physicalName,
                            field.Name,
                            field.Schema.ReferencePath ?? string.Empty,
                            field.Required ? "1" : "0",
                            field.Schema.AuthoringOnly ? "1" : "0",
                            field.Schema.ResolveAuthoringVisibility(TableVisibility(table)) ?? string.Empty
                        }));
                }

                if (table.Parent == null &&
                    protectedRecordIds != null &&
                    protectedRecordIds.TryGetValue(
                        table.RootPropertyName,
                        out IReadOnlyList<string> protectedIds))
                {
                    for (int protectedIndex = 0;
                         protectedIndex < protectedIds.Count;
                         protectedIndex++)
                    {
                        AddConstantDefinedName(
                            workbookPart,
                            "ZGS_META_PROTECTED_" +
                            tableId.ToString(CultureInfo.InvariantCulture) + "_" +
                            (protectedIndex + 1).ToString(CultureInfo.InvariantCulture),
                            physicalName + "\t" + protectedIds[protectedIndex]);
                    }
                }
            }
        }

        private static void AddConstantDefinedName(
            WorkbookPart workbookPart,
            string name,
            string value)
        {
            AddPipelineDefinedName(
                workbookPart,
                name,
                "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"");
        }

        private static void AddPipelineDefinedName(
            WorkbookPart workbookPart,
            string name,
            string formula)
        {
            DefinedNames names = workbookPart.Workbook.GetFirstChild<DefinedNames>();
            if (names == null)
            {
                names = new DefinedNames();
                workbookPart.Workbook.Append(names);
            }

            DefinedName existing = names.Elements<DefinedName>()
                .SingleOrDefault(value => string.Equals(
                    value.Name?.Value,
                    name,
                    StringComparison.Ordinal));
            if (existing == null)
            {
                names.Append(new DefinedName { Name = name, Text = formula });
            }
            else
            {
                existing.Text = formula;
                existing.LocalSheetId = null;
            }
        }

        private static string DefinedNameToken(string value)
        {
            var builder = new StringBuilder();
            foreach (char character in value ?? string.Empty)
            {
                if ((character >= 'A' && character <= 'Z') ||
                    (character >= 'a' && character <= 'z') ||
                    (character >= '0' && character <= '9') ||
                    character == '_')
                {
                    builder.Append(character);
                }
                else
                {
                    builder.Append('_').Append(
                        ((int)character).ToString("X4", CultureInfo.InvariantCulture));
                }
            }

            return builder.ToString();
        }

        private static Row GetOrCreateRow(
            IDictionary<uint, Row> rows,
            uint rowIndex,
            bool hidden)
        {
            if (!rows.TryGetValue(rowIndex, out Row row))
            {
                row = new Row { RowIndex = rowIndex, Hidden = hidden };
                rows.Add(rowIndex, row);
            }

            return row;
        }

        private static DataValidation CreateFieldValidation(
            TableDefinition table,
            FieldDefinition field,
            int fieldIndex,
            int firstColumnIndex = 1,
            uint firstDataRowIndex = 3U)
        {
            string columnName = ColumnName(
                firstColumnIndex + fieldIndex + table.FieldColumnOffset - 1);
            var validation = new DataValidation
            {
                AllowBlank = !field.Required,
                ShowErrorMessage = true,
                ShowInputMessage = true,
                ErrorStyle = DataValidationErrorStyleValues.Stop,
                ErrorTitle = "配置值无效",
                Error = "请按字段约束输入；保存后仍需执行 Check。",
                PromptTitle = ValidationTitle(field),
                SequenceOfReferences = new ListValue<StringValue>
                {
                    InnerText = columnName + firstDataRowIndex.ToString(CultureInfo.InvariantCulture) +
                                ":" + columnName + "1048576"
                }
            };

            if (field.Schema.EnumValues.Count != 0)
            {
                validation.Type = DataValidationValues.List;
                validation.Prompt = field.Required ? "必填；请从下拉选项选择。" : "请从下拉选项选择。";
                validation.Formula1 = new Formula1("=" + EnumRangeName(table.SheetName, field.Name));
                return validation;
            }

            if (field.Schema.Type == ConfigSchemaType.Boolean)
            {
                validation.Type = DataValidationValues.List;
                validation.Prompt = field.Required ? "必填；请选择 TRUE 或 FALSE。" : "请选择 TRUE 或 FALSE。";
                validation.Formula1 = new Formula1("\"TRUE,FALSE\"");
                return validation;
            }

            bool integer = field.Schema.Type == ConfigSchemaType.Integer;
            if (!integer && field.Schema.Type != ConfigSchemaType.Number)
            {
                return null;
            }

            double? minimum = field.Schema.ExclusiveMinimum ?? field.Schema.Minimum;
            double? maximum = field.Schema.ExclusiveMaximum ?? field.Schema.Maximum;
            bool minimumExclusive = field.Schema.ExclusiveMinimum.HasValue;
            bool maximumExclusive = field.Schema.ExclusiveMaximum.HasValue;
            validation.Prompt = field.Required ? "必填；请输入符合范围的数值。" : "请输入符合范围的数值。";
            if (!minimum.HasValue && !maximum.HasValue)
            {
                if (!integer)
                {
                    return null;
                }

                return CreateCustomNumericValidation(
                    validation,
                    columnName,
                    true,
                    null,
                    false,
                    null,
                    false,
                    field.Required,
                    firstDataRowIndex);
            }

            if (minimum.HasValue && maximum.HasValue &&
                (minimumExclusive || maximumExclusive))
            {
                return CreateCustomNumericValidation(
                    validation,
                    columnName,
                    integer,
                    minimum,
                    minimumExclusive,
                    maximum,
                    maximumExclusive,
                    field.Required,
                    firstDataRowIndex);
            }

            validation.Type = integer ? DataValidationValues.Whole : DataValidationValues.Decimal;
            if (minimum.HasValue && maximum.HasValue)
            {
                validation.Operator = DataValidationOperatorValues.Between;
                validation.Formula1 = new Formula1(CanonicalNumberWriter.Write(minimum.Value));
                validation.Formula2 = new Formula2(CanonicalNumberWriter.Write(maximum.Value));
            }
            else if (minimum.HasValue)
            {
                validation.Operator = minimumExclusive
                    ? DataValidationOperatorValues.GreaterThan
                    : DataValidationOperatorValues.GreaterThanOrEqual;
                validation.Formula1 = new Formula1(CanonicalNumberWriter.Write(minimum.Value));
            }
            else
            {
                validation.Operator = maximumExclusive
                    ? DataValidationOperatorValues.LessThan
                    : DataValidationOperatorValues.LessThanOrEqual;
                validation.Formula1 = new Formula1(CanonicalNumberWriter.Write(maximum.Value));
            }

            return validation;
        }

        private static DataValidation CreateCustomNumericValidation(
            DataValidation validation,
            string columnName,
            bool integer,
            double? minimum,
            bool minimumExclusive,
            double? maximum,
            bool maximumExclusive,
            bool required,
            uint firstDataRowIndex)
        {
            string cell = columnName + firstDataRowIndex.ToString(CultureInfo.InvariantCulture);
            var conditions = new List<string> { "ISNUMBER(" + cell + ")" };
            if (integer)
            {
                conditions.Add("MOD(" + cell + ",1)=0");
            }

            if (minimum.HasValue)
            {
                conditions.Add(
                    cell + (minimumExclusive ? ">" : ">=") + CanonicalNumberWriter.Write(minimum.Value));
            }

            if (maximum.HasValue)
            {
                conditions.Add(
                    cell + (maximumExclusive ? "<" : "<=") + CanonicalNumberWriter.Write(maximum.Value));
            }

            string predicate = "AND(" + string.Join(",", conditions) + ")";
            validation.Type = DataValidationValues.Custom;
            validation.Formula1 = new Formula1(
                required ? "=" + predicate : "=OR(" + cell + "=\"\"," + predicate + ")");
            return validation;
        }

        private static string ValidationTitle(FieldDefinition field)
        {
            string title = field.Schema.Title ?? field.Name;
            return title.Length <= 30 ? title : title.Substring(0, 30);
        }

        private static void AddBusinessTable(
            WorksheetPart worksheetPart,
            Worksheet worksheet,
            TableDefinition definition,
            IReadOnlyList<string> displayHeaders,
            int firstColumnIndex,
            string lastColumn,
            uint lastDataRow,
            uint tableId,
            uint headerRowIndex = 2U)
        {
            string reference = ColumnName(firstColumnIndex) +
                                headerRowIndex.ToString(CultureInfo.InvariantCulture) + ":" + lastColumn +
                                lastDataRow.ToString(CultureInfo.InvariantCulture);
            string tableName = BusinessTableName(definition.SheetName, tableId);
            var tableColumns = new TableColumns { Count = (uint)displayHeaders.Count };
            for (int columnIndex = 0; columnIndex < displayHeaders.Count; columnIndex++)
            {
                tableColumns.Append(new TableColumn
                {
                    Id = (uint)columnIndex + 1U,
                    Name = displayHeaders[columnIndex]
                });
            }

            TableDefinitionPart tablePart = worksheetPart.AddNewPart<TableDefinitionPart>(
                "rIdTable" + tableId.ToString(CultureInfo.InvariantCulture));
            tablePart.Table = new Table(
                new AutoFilter { Reference = reference },
                tableColumns,
                new TableStyleInfo
                {
                    Name = "TableStyleMedium2",
                    ShowFirstColumn = false,
                    ShowLastColumn = false,
                    ShowRowStripes = true,
                    ShowColumnStripes = false
                })
            {
                Id = tableId,
                Name = tableName,
                DisplayName = tableName,
                Reference = reference,
                TotalsRowShown = false
            };
            tablePart.Table.Save();
            TableParts tableParts = worksheet.GetFirstChild<TableParts>();
            if (tableParts == null)
            {
                tableParts = new TableParts();
                worksheet.Append(tableParts);
            }

            tableParts.Append(new TablePart { Id = worksheetPart.GetIdOfPart(tablePart) });
            tableParts.Count = (uint)tableParts.ChildElements.Count;
        }

        internal static string BusinessTableName(string sheetName, uint tableId)
        {
            var builder = new StringBuilder("ZGS_");
            foreach (char value in sheetName)
            {
                builder.Append(char.IsLetterOrDigit(value) || value == '_' ? value : '_');
            }

            builder.Append('_').Append(tableId.ToString(CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static WorksheetPart AddWorksheetPart(WorkbookPart workbookPart, uint sheetId)
        {
            return workbookPart.AddNewPart<WorksheetPart>(
                "rIdSheet" + sheetId.ToString(CultureInfo.InvariantCulture));
        }

        private static string UniqueDisplayHeader(
            string title,
            string fieldName,
            ISet<string> usedHeaders)
        {
            string candidate = FitDisplayHeader(title, string.Empty);
            if (usedHeaders.Add(candidate))
            {
                return candidate;
            }

            candidate = FitDisplayHeader(title, " (" + fieldName + ")");
            if (usedHeaders.Add(candidate))
            {
                return candidate;
            }

            int suffix = 2;
            while (!usedHeaders.Add(candidate))
            {
                candidate = FitDisplayHeader(
                    title,
                    " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")");
                suffix++;
            }

            return candidate;
        }

        private static string FitDisplayHeader(string title, string suffix)
        {
            string safeTitle = title ?? string.Empty;
            string safeSuffix = suffix ?? string.Empty;
            if (safeSuffix.Length >= MaximumTableColumnNameLength)
            {
                return TruncateText(safeSuffix, MaximumTableColumnNameLength);
            }

            return TruncateText(
                       safeTitle,
                       MaximumTableColumnNameLength - safeSuffix.Length) +
                   safeSuffix;
        }

        private static string TruncateText(string value, int maximumLength)
        {
            if (value.Length <= maximumLength)
            {
                return value;
            }

            int length = maximumLength;
            if (length > 0 && char.IsHighSurrogate(value[length - 1]))
            {
                length--;
            }

            return value.Substring(0, length);
        }
    }
}
