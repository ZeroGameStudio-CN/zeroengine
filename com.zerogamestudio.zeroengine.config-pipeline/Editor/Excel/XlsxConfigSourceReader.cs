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
    public sealed partial class XlsxConfigSourceReader : IConfigSourceReader
    {
        private static readonly HashSet<string> RequiredInternalSheets =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "_zgs_schema",
                "_zgs_meta",
                "_zgs_lists"
            };

        private static readonly HashSet<string> OptionalInternalSheets =
            new HashSet<string>(StringComparer.Ordinal)
            {
                XlsxConfigWorkbookWriter.NavigationSheetName
            };

        private static readonly HashSet<string> ForbiddenAutomationRelationshipTypes =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/connections",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/queryTable",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/oleObject",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/package",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/control",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/externalLink",
                "http://schemas.microsoft.com/office/2006/relationships/activeXControlBinary",
                "http://schemas.microsoft.com/office/2007/relationships/customData",
                "http://schemas.microsoft.com/office/2007/relationships/customDataProps",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/connections",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/queryTable",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/oleObject",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/package",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/control",
                "http://purl.oclc.org/ooxml/officeDocument/relationships/externalLink"
            };

        private readonly ConfigSchema schema;
        private readonly XlsxWorkbookLimits limits;
        private readonly HashSet<string> ownedRootProperties;
        private readonly bool allowMacros;

        public XlsxConfigSourceReader(
            ConfigSchema schema,
            XlsxWorkbookLimits limits = null,
            IEnumerable<string> ownedRootProperties = null)
            : this(schema, limits, ownedRootProperties, false)
        {
        }

        public XlsxConfigSourceReader(
            ConfigSchema schema,
            XlsxWorkbookLimits limits,
            IEnumerable<string> ownedRootProperties,
            bool allowMacros)
        {
            this.schema = schema ?? throw new ArgumentNullException(nameof(schema));
            this.limits = limits ?? new XlsxWorkbookLimits();
            this.ownedRootProperties = ownedRootProperties == null
                ? null
                : new HashSet<string>(ownedRootProperties, StringComparer.Ordinal);
            this.allowMacros = allowMacros;
        }

        public ConfigDocument Read(Stream source, ConfigReadContext context)
        {
            return ReadWithSourceMap(source, context, string.Empty).Document;
        }

        public XlsxReadResult ReadWithSourceMap(
            Stream source,
            ConfigReadContext context,
            string workbookName)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (source.CanSeek && source.Length > limits.MaximumCompressedBytes)
            {
                throw new XlsxConfigException(
                    "XLSX_COMPRESSED_LIMIT",
                    "Workbook exceeds the compressed-size limit.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            SpreadsheetDocument opened;
            try
            {
                opened = SpreadsheetDocument.Open(
                    source,
                    false,
                    new OpenSettings
                    {
                        AutoSave = false,
                        MaxCharactersInPart = limits.MaximumExpandedBytes
                    });
            }
            catch (Exception exception) when (
                exception is OpenXmlPackageException ||
                exception is InvalidDataException ||
                exception is FileFormatException)
            {
                throw new XlsxConfigException(
                    "XLSX_OPEN_FAILED",
                    "Workbook is encrypted, corrupt, or not a supported XLSX package.",
                    workbookName,
                    null,
                    null,
                    null);
            }

            using (SpreadsheetDocument workbook = opened)
            {
                WorkbookPart workbookPart = workbook.WorkbookPart ??
                    throw new XlsxConfigException("XLSX_WORKBOOK_MISSING", "Workbook part is missing.");
                ValidateSafeAuthoringPackage(workbook, allowMacros, workbookName);
                EnforceExpandedLimit(workbookPart);
                List<TableDefinition> tables = DiscoverTables();
                Dictionary<string, string> metadata = ReadMetadata(workbookPart);
                int workbookFormatVersion = ValidateMetadata(metadata, context);
                Dictionary<TableDefinition, TableLocation> tableLocations =
                    LocateTables(workbookPart, tables);
                if (workbookFormatVersion == 1)
                {
                    ValidateSheets(workbookPart, tables);
                }
                else
                {
                    ValidateGroupedSheets(workbookPart, tableLocations);
                }

                var sourceMap = new List<XlsxSourceMapEntry>();
                var rowsByTable = new Dictionary<TableDefinition, List<ReadRow>>();
                foreach (TableDefinition table in tables)
                {
                    TableLocation location = tableLocations[table];
                    List<ReadRow> rows = ReadTable(
                        workbookPart,
                        location.WorksheetPart,
                        table,
                        location,
                        context.ConfigSetId,
                        workbookName,
                        sourceMap);
                    rowsByTable.Add(table, rows);
                }

                foreach (TableDefinition table in tables
                             .Where(value => value.Parent != null)
                             .OrderByDescending(value => value.Depth))
                {
                    AttachChildRows(table, rowsByTable, workbookName);
                }

                var rootProperties = new List<ConfigProperty>();
                foreach (TableDefinition table in tables.Where(value => value.Parent == null))
                {
                    List<ReadRow> rows = rowsByTable[table];
                    AddSourceMap(table, rows, "$/" + EscapePointer(table.RootPropertyName), workbookName, sourceMap);
                    rootProperties.Add(new ConfigProperty(
                        table.RootPropertyName,
                        new ConfigArrayNode(rows.Select(row => row.Value))));
                }

                return new XlsxReadResult(
                    new ConfigDocument(
                        context.ConfigSetId,
                        context.SchemaId,
                        context.SchemaVersion,
                        new ConfigObjectNode(rootProperties)),
                    metadata["workbookBaseHash"],
                    sourceMap);
            }
        }

        private List<TableDefinition> DiscoverTables()
        {
            var tables = new List<TableDefinition>();
            var sheetNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfigSchemaProperty property in schema.Root.Properties)
            {
                if (ownedRootProperties != null && !ownedRootProperties.Contains(property.Name))
                {
                    continue;
                }

                ConfigSchemaNode array = property.Schema;
                if (array.Type != ConfigSchemaType.Array || string.IsNullOrEmpty(array.Sheet))
                {
                    continue;
                }

                AddTable(tables, sheetNames, property.Name, property.Name, array, null);
            }

            if (ownedRootProperties != null &&
                !ownedRootProperties.SetEquals(tables.Select(table => table.RootPropertyName)))
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_OWNER_INVALID",
                    "Workbook ownership names must match declared top-level x-zgs-sheet tables.");
            }

            return tables;
        }

        private void AddTable(
            List<TableDefinition> tables,
            HashSet<string> sheetNames,
            string rootPropertyName,
            string propertyName,
            ConfigSchemaNode array,
            TableDefinition parent)
        {
            if (array.Items?.Type != ConfigSchemaType.Object ||
                string.IsNullOrEmpty(array.Sheet) ||
                !sheetNames.Add(array.Sheet) ||
                RequiredInternalSheets.Contains(array.Sheet) ||
                OptionalInternalSheets.Contains(array.Sheet))
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_SCHEMA_INVALID",
                    "Every table requires a unique x-zgs-sheet and object items schema.");
            }

            var fields = new List<FieldDefinition>();
            AddScalarFields(array.Items, string.Empty, fields);
            if (fields.Count + (parent == null ? 0 : 1) > limits.MaximumColumnsPerSheet)
            {
                throw new XlsxConfigException("XLSX_COLUMN_LIMIT", "Sheet exceeds the declared-column limit.");
            }

            List<FieldDefinition> primaryKeys = fields
                .Where(field => field.Schema.PrimaryKey)
                .ToList();
            if (primaryKeys.Count == 0 ||
                primaryKeys.Any(primaryKey =>
                    primaryKey.Schema.Type != ConfigSchemaType.String || primaryKey.Name.Contains(".")))
            {
                throw new XlsxConfigException(
                    "XLSX_PRIMARY_KEY_REQUIRED",
                    "Each table requires one or more top-level string primary keys.");
            }

            if (parent != null && parent.PrimaryKeys.Count != 1)
            {
                throw new XlsxConfigException(
                    "XLSX_COMPOSITE_PARENT_KEY_UNSUPPORTED",
                    "Child tables currently require a parent table with exactly one primary key.");
            }

            if (parent != null &&
                (string.IsNullOrEmpty(array.ParentKey) ||
                 string.IsNullOrEmpty(array.OrderField) ||
                 fields.Any(field => field.Name == array.ParentKey) ||
                 !fields.Any(field => field.Name == array.OrderField)))
            {
                throw new XlsxConfigException(
                    "XLSX_CHILD_TABLE_SCHEMA_INVALID",
                    "Child tables require a synthetic parent-key column and explicit order field.");
            }

            var table = new TableDefinition(
                rootPropertyName,
                propertyName,
                array.Sheet,
                array,
                fields,
                primaryKeys,
                parent);
            tables.Add(table);
            foreach (ConfigSchemaProperty child in array.Items.Properties
                         .Where(field => field.Schema.Type == ConfigSchemaType.Array && field.Schema.InlineValueField == null))
            {
                AddTable(tables, sheetNames, rootPropertyName, child.Name, child.Schema, table);
            }
        }

        private static void AddScalarFields(
            ConfigSchemaNode objectSchema,
            string prefix,
            List<FieldDefinition> fields)
        {
            foreach (ConfigSchemaProperty property in objectSchema.Properties)
            {
                string path = string.IsNullOrEmpty(prefix)
                    ? property.Name
                    : prefix + "." + property.Name;
                if (property.Schema.Type == ConfigSchemaType.Object)
                {
                    AddScalarFields(property.Schema, path, fields);
                }
                else if (property.Schema.Type != ConfigSchemaType.Array || property.Schema.InlineValueField != null)
                {
                    fields.Add(new FieldDefinition(path, property.Schema));
                }
            }
        }

        private void ValidateSheets(WorkbookPart workbookPart, IReadOnlyList<TableDefinition> tables)
        {
            List<Sheet> sheets = workbookPart.Workbook.Sheets?.Elements<Sheet>().ToList() ??
                                 new List<Sheet>();
            int optionalSheetCount = sheets.Count(
                sheet => OptionalInternalSheets.Contains(sheet.Name.Value));
            int quotaSheetCount = sheets.Count - (optionalSheetCount == 1 ? 1 : 0);
            if (quotaSheetCount > limits.MaximumWorksheetCount)
            {
                throw new XlsxConfigException(
                    "XLSX_SHEET_LIMIT",
                    "Workbook exceeds the worksheet-count limit.");
            }

            var allowed = new HashSet<string>(RequiredInternalSheets, StringComparer.Ordinal);
            allowed.UnionWith(OptionalInternalSheets);
            var required = new HashSet<string>(RequiredInternalSheets, StringComparer.Ordinal);
            foreach (TableDefinition table in tables)
            {
                allowed.Add(table.SheetName);
                required.Add(table.SheetName);
            }

            foreach (Sheet sheet in sheets)
            {
                if (!allowed.Remove(sheet.Name.Value))
                {
                    throw new XlsxConfigException(
                        "XLSX_UNKNOWN_SHEET",
                        "Workbook contains unknown or duplicate sheet '" + sheet.Name + "'.");
                }

                required.Remove(sheet.Name.Value);
                if (!RequiredInternalSheets.Contains(sheet.Name.Value) &&
                    !OptionalInternalSheets.Contains(sheet.Name.Value) &&
                    !tables.Where(table => table.SheetName == sheet.Name.Value).All(table => TableVisibility(table) == "inactive") &&
                    sheet.State != null &&
                    sheet.State.Value != SheetStateValues.Visible)
                {
                    throw new XlsxConfigException(
                        "XLSX_DATA_SHEET_HIDDEN",
                        "Declared data sheets cannot be hidden.");
                }
            }

            if (required.Count != 0)
            {
                throw new XlsxConfigException(
                    "XLSX_SHEET_MISSING",
                    "Workbook is missing one or more declared/internal sheets.");
            }

            Sheet firstSheet = sheets.FirstOrDefault();
            if (firstSheet == null ||
                !string.Equals(firstSheet.Name.Value, "_zgs_schema", StringComparison.Ordinal))
            {
                throw new XlsxConfigException(
                    "XLSX_SCHEMA_SHEET_ORDER",
                    "_zgs_schema must be the first worksheet.");
            }
        }

        private Dictionary<TableDefinition, TableLocation> LocateTables(
            WorkbookPart workbookPart,
            IReadOnlyList<TableDefinition> tables)
        {
            var expected = new Dictionary<string, TableDefinition>(StringComparer.Ordinal);
            for (int index = 0; index < tables.Count; index++)
            {
                expected.Add(
                    XlsxConfigWorkbookWriter.BusinessTableName(tables[index].SheetName, (uint)index + 1U),
                    tables[index]);
            }

            var locations = new Dictionary<TableDefinition, TableLocation>();
            foreach (WorksheetPart worksheetPart in workbookPart.WorksheetParts)
            {
                string relationshipId = workbookPart.GetIdOfPart(worksheetPart);
                Sheet sheet = workbookPart.Workbook.Sheets.Elements<Sheet>()
                    .Single(value => string.Equals(value.Id?.Value, relationshipId, StringComparison.Ordinal));
                foreach (TableDefinitionPart tablePart in worksheetPart.TableDefinitionParts)
                {
                    Table excelTable = tablePart.Table ?? throw new XlsxConfigException(
                        "XLSX_TABLE_DEFINITION_INVALID",
                        "Workbook contains an invalid Excel table definition.");
                    string name = excelTable.Name?.Value ?? excelTable.DisplayName?.Value;
                    if (string.IsNullOrEmpty(name) || !expected.TryGetValue(name, out TableDefinition table))
                    {
                        throw new XlsxConfigException(
                            "XLSX_UNKNOWN_TABLE",
                            "Workbook contains an unknown Excel table '" + (name ?? string.Empty) + "'.");
                    }

                    if (locations.ContainsKey(table))
                    {
                        throw new XlsxConfigException(
                            "XLSX_TABLE_DUPLICATE",
                            "Workbook contains duplicate Excel table '" + name + "'.");
                    }

                    ParseRange(
                        excelTable.Reference?.Value,
                        out int firstColumn,
                        out uint headerRow,
                        out int lastColumn,
                        out uint lastRow);
                    if (firstColumn < 1 || lastColumn > 16384 ||
                        headerRow < 2U || lastRow > 1048576U ||
                        lastRow <= headerRow ||
                        lastColumn - firstColumn + 1 != table.ColumnCount ||
                        excelTable.TableColumns?.Count?.Value != (uint)table.ColumnCount)
                    {
                        throw new XlsxConfigException(
                            "XLSX_TABLE_RANGE_INVALID",
                            "Excel table '" + name + "' does not match the Schema shape.");
                    }

                    if ((ulong)lastRow - headerRow >
                        (ulong)limits.MaximumRowsPerSheet)
                    {
                        throw new XlsxConfigException(
                            "XLSX_ROW_LIMIT",
                            "Excel table '" + name +
                            "' exceeds the configured data-row span limit.");
                    }

                    locations.Add(table, new TableLocation(
                        worksheetPart,
                        sheet.Name.Value,
                        firstColumn,
                        lastColumn,
                        headerRow,
                        lastRow));
                }
            }

            if (locations.Count != tables.Count)
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_MISSING",
                    "Workbook is missing one or more declared Excel tables.");
            }

            return locations;
        }

        private void ValidateGroupedSheets(
            WorkbookPart workbookPart,
            IReadOnlyDictionary<TableDefinition, TableLocation> tableLocations)
        {
            IEnumerable<TableLocation> locations = tableLocations.Values;
            var inactiveSheets = new HashSet<string>(tableLocations.GroupBy(pair => pair.Value.WorksheetName)
                .Where(group => group.All(pair => TableVisibility(pair.Key) == "inactive"))
                .Select(group => group.Key), StringComparer.Ordinal);
            List<Sheet> sheets = workbookPart.Workbook.Sheets?.Elements<Sheet>().ToList() ??
                                 new List<Sheet>();
            int optionalSheetCount = sheets.Count(
                sheet => OptionalInternalSheets.Contains(sheet.Name.Value));
            int quotaSheetCount = sheets.Count - (optionalSheetCount == 1 ? 1 : 0);
            if (quotaSheetCount > limits.MaximumWorksheetCount)
            {
                throw new XlsxConfigException(
                    "XLSX_SHEET_LIMIT",
                    "Workbook exceeds the worksheet-count limit.");
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dataSheets = new HashSet<string>(
                locations.Select(location => location.WorksheetName),
                StringComparer.Ordinal);
            var requiredInternal = new HashSet<string>(RequiredInternalSheets, StringComparer.Ordinal);
            foreach (Sheet sheet in sheets)
            {
                string name = sheet.Name?.Value ?? string.Empty;
                if (!names.Add(name))
                {
                    throw new XlsxConfigException(
                        "XLSX_UNKNOWN_SHEET",
                        "Workbook contains duplicate Sheet '" + name + "'.");
                }

                if (RequiredInternalSheets.Contains(name))
                {
                    requiredInternal.Remove(name);
                    if (sheet.State == null || sheet.State.Value != SheetStateValues.VeryHidden)
                    {
                        throw new XlsxConfigException(
                            "XLSX_INTERNAL_SHEET_VISIBLE",
                            "Internal Sheet '" + name + "' must remain very hidden.");
                    }

                    continue;
                }

                if (OptionalInternalSheets.Contains(name))
                {
                    continue;
                }

                if (!dataSheets.Contains(name))
                {
                    throw new XlsxConfigException(
                        "XLSX_UNKNOWN_SHEET",
                        "Workbook contains unknown Sheet '" + name + "'.");
                }

                if (!inactiveSheets.Contains(name) && sheet.State != null && sheet.State.Value != SheetStateValues.Visible)
                {
                    throw new XlsxConfigException(
                        "XLSX_DATA_SHEET_HIDDEN",
                        "Authoring Sheets cannot be hidden.");
                }
            }

            if (requiredInternal.Count != 0 || dataSheets.Except(names, StringComparer.Ordinal).Any())
            {
                throw new XlsxConfigException(
                    "XLSX_SHEET_MISSING",
                    "Workbook is missing one or more declared/internal Sheets.");
            }

            Sheet firstSheet = sheets.FirstOrDefault();
            if (firstSheet == null ||
                !string.Equals(firstSheet.Name.Value, "_zgs_schema", StringComparison.Ordinal))
            {
                throw new XlsxConfigException(
                    "XLSX_SCHEMA_SHEET_ORDER",
                    "_zgs_schema must be the first worksheet.");
            }
        }

        private static void ParseRange(
            string reference,
            out int firstColumn,
            out uint firstRow,
            out int lastColumn,
            out uint lastRow)
        {
            string[] parts = (reference ?? string.Empty).Split(':');
            if (parts.Length != 2)
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_RANGE_INVALID",
                    "Excel table range is invalid.");
            }

            ParseCoordinate(parts[0], out firstColumn, out firstRow);
            ParseCoordinate(parts[1], out lastColumn, out lastRow);
            if (firstColumn > lastColumn || firstRow > lastRow)
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_RANGE_INVALID",
                    "Excel table range is invalid.");
            }
        }

        private static void ParseCoordinate(string reference, out int column, out uint row)
        {
            string value = (reference ?? string.Empty).Replace("$", string.Empty);
            int split = 0;
            while (split < value.Length && char.IsLetter(value[split]))
            {
                split++;
            }

            if (split == 0 || split == value.Length ||
                !uint.TryParse(
                    value.Substring(split),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out row) || row == 0U)
            {
                throw new XlsxConfigException(
                    "XLSX_TABLE_RANGE_INVALID",
                    "Excel table range is invalid.");
            }

            column = ParseColumn(value.Substring(0, split));
        }

        private static Dictionary<string, string> ReadMetadata(WorkbookPart workbookPart)
        {
            Sheet sheet = FindSheet(workbookPart, "_zgs_meta");
            WorksheetPart worksheetPart =
                (WorksheetPart)workbookPart.GetPartById(sheet.Id.Value);
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Row row in worksheetPart.Worksheet.GetFirstChild<SheetData>().Elements<Row>())
            {
                List<Cell> cells = row.Elements<Cell>().ToList();
                if (cells.Count < 2)
                {
                    continue;
                }

                string key = ReadCellText(workbookPart, cells[0]);
                string value = ReadCellText(workbookPart, cells[1]);
                if (metadata.ContainsKey(key))
                {
                    throw new XlsxConfigException(
                        "XLSX_META_DUPLICATE",
                        "Duplicate metadata key '" + key + "'.");
                }

                metadata.Add(key, value);
            }

            return metadata;
        }

        private int ValidateMetadata(
            IReadOnlyDictionary<string, string> metadata,
            ConfigReadContext context)
        {
            if (!metadata.TryGetValue("toolFormatVersion", out string formatText) ||
                !int.TryParse(formatText, NumberStyles.None, CultureInfo.InvariantCulture, out int formatVersion) ||
                formatVersion < 1 || formatVersion > XlsxConfigWorkbookWriter.WorkbookFormatVersion)
            {
                throw new XlsxConfigException(
                    "XLSX_META_MISMATCH",
                    "Workbook metadata 'toolFormatVersion' is not supported.");
            }

            RequireMetadata(metadata, "schemaId", schema.SchemaId);
            RequireMetadata(
                metadata,
                "schemaVersion",
                schema.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            RequireMetadata(metadata, "schemaHash", schema.SchemaHash);
            RequireMetadata(metadata, "configSetId", context.ConfigSetId);
            if (!metadata.TryGetValue("workbookBaseHash", out string baseHash) ||
                baseHash.Length != 64)
            {
                throw new XlsxConfigException(
                    "XLSX_META_BASE_HASH",
                    "Workbook base hash is missing or invalid.");
            }

            if (!string.Equals(context.SchemaId, schema.SchemaId, StringComparison.Ordinal) ||
                context.SchemaVersion != schema.SchemaVersion)
            {
                throw new XlsxConfigException(
                    "XLSX_CONTEXT_SCHEMA_MISMATCH",
                    "Read context does not match the selected schema.");
            }

            return formatVersion;
        }
    }

    public sealed class XlsxConfigException : Exception
    {
        public XlsxConfigException(string code, string message)
            : this(code, message, null, null, null, null)
        {
        }

        public XlsxConfigException(
            string code,
            string message,
            string workbook,
            string sheet,
            int? row,
            int? column)
            : base(message)
        {
            Code = code;
            Workbook = workbook;
            Sheet = sheet;
            Row = row;
            Column = column;
        }

        public string Code { get; }

        public string Workbook { get; }

        public string Sheet { get; }

        public int? Row { get; }

        public int? Column { get; }
    }
}
