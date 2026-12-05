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
        private sealed class AuthoringFidelitySnapshot
        {
            private readonly byte[] vbaProject;
            private readonly Dictionary<string, string> codeNames;
            private readonly Dictionary<string, string> designerDefinedNames;
            private readonly Dictionary<string, string> designerCells;

            private AuthoringFidelitySnapshot(
                byte[] vbaProject,
                Dictionary<string, string> codeNames,
                Dictionary<string, string> designerDefinedNames,
                Dictionary<string, string> designerCells)
            {
                this.vbaProject = vbaProject;
                this.codeNames = codeNames;
                this.designerDefinedNames = designerDefinedNames;
                this.designerCells = designerCells;
            }

            public static AuthoringFidelitySnapshot Capture(
                WorkbookPart sourcePart,
                WorkbookPart generatedPart)
            {
                var generatedDefinedNames = new HashSet<string>(StringComparer.Ordinal);
                var generatedPipelineNames = new HashSet<string>(StringComparer.Ordinal);
                DefinedNames generatedNames =
                    generatedPart.Workbook.GetFirstChild<DefinedNames>();
                if (generatedNames != null)
                {
                    foreach (DefinedName name in generatedNames.Elements<DefinedName>())
                    {
                        generatedDefinedNames.Add(DefinedNameKey(name));
                        if (IsPipelineDefinedName(name.Name?.Value))
                        {
                            generatedPipelineNames.Add(name.Name.Value);
                        }
                    }
                }

                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                DefinedNames sourceNames = sourcePart.Workbook.GetFirstChild<DefinedNames>();
                if (sourceNames != null)
                {
                    foreach (DefinedName name in sourceNames.Elements<DefinedName>())
                    {
                        string key = DefinedNameKey(name);
                        bool stalePipelineName = IsPipelineDefinedName(name.Name?.Value) &&
                                                 !generatedPipelineNames.Contains(name.Name.Value);
                        if (!generatedDefinedNames.Contains(key) && !stalePipelineName)
                        {
                            names.Add(key, name.OuterXml);
                        }
                    }
                }

                var sheetCodeNames = new Dictionary<string, string>(StringComparer.Ordinal);
                var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, WorksheetPart> entry in WorksheetMap(sourcePart))
                {
                    sheetCodeNames.Add(entry.Key, CodeName(entry.Value));
                    if (PipelineSheets.Contains(entry.Key))
                    {
                        continue;
                    }

                    List<ManagedRange> managedRanges = entry.Value.TableDefinitionParts
                        .Select(part => ManagedRange.FromTable(part.Table))
                        .ToList();
                    bool generatedHasAuthoringActions =
                        HasAuthoringActions(generatedPart, entry.Key);
                    HashSet<string> actionCells = AuthoringActionCells(sourcePart, entry.Key);
                    foreach (Cell cell in entry.Value.Worksheet.Descendants<Cell>())
                    {
                        string reference = cell.CellReference?.Value;
                        int column = ColumnOf(reference);
                        uint row = RowOf(reference);
                        if (managedRanges.Any(range => range.Contains(column, row)) ||
                            (generatedHasAuthoringActions && actionCells.Contains(reference)))
                        {
                            continue;
                        }

                        cells.Add(entry.Key + "!" + reference, cell.OuterXml);
                    }
                }

                return new AuthoringFidelitySnapshot(
                    ReadVbaProject(sourcePart),
                    sheetCodeNames,
                    names,
                    cells);
            }

            public void Verify(WorkbookPart sourcePart)
            {
                byte[] candidateVba = ReadVbaProject(sourcePart);
                if ((vbaProject == null) != (candidateVba == null) ||
                    (vbaProject != null && !vbaProject.SequenceEqual(candidateVba)))
                {
                    throw new InvalidDataException(
                        "CONFIG_WORKBOOK_VBA_FIDELITY_FAILED");
                }

                Dictionary<string, WorksheetPart> sheets = WorksheetMap(sourcePart);
                foreach (KeyValuePair<string, string> expected in codeNames)
                {
                    if (!sheets.TryGetValue(expected.Key, out WorksheetPart sheet) ||
                        !string.Equals(CodeName(sheet), expected.Value, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            "CONFIG_WORKBOOK_SHEET_CODENAME_FIDELITY_FAILED: " + expected.Key);
                    }
                }

                var actualNames = new Dictionary<string, string>(StringComparer.Ordinal);
                DefinedNames names = sourcePart.Workbook.GetFirstChild<DefinedNames>();
                if (names != null)
                {
                    foreach (DefinedName name in names.Elements<DefinedName>())
                    {
                        actualNames[DefinedNameKey(name)] = name.OuterXml;
                    }
                }

                foreach (KeyValuePair<string, string> expected in designerDefinedNames)
                {
                    if (!actualNames.TryGetValue(expected.Key, out string actual) ||
                        !string.Equals(actual, expected.Value, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            "CONFIG_WORKBOOK_DEFINED_NAME_FIDELITY_FAILED: " + expected.Key);
                    }
                }

                var actualCells = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, WorksheetPart> entry in sheets)
                {
                    if (PipelineSheets.Contains(entry.Key))
                    {
                        continue;
                    }

                    foreach (Cell cell in entry.Value.Worksheet.Descendants<Cell>())
                    {
                        string reference = cell.CellReference?.Value;
                        actualCells[entry.Key + "!" + reference] = cell.OuterXml;
                    }
                }

                foreach (KeyValuePair<string, string> expected in designerCells)
                {
                    if (!actualCells.TryGetValue(expected.Key, out string actual) ||
                        !string.Equals(actual, expected.Value, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            "CONFIG_WORKBOOK_DESIGNER_CELL_FIDELITY_FAILED: " + expected.Key);
                    }
                }
            }
        }

        private static bool HasAuthoringActions(
            WorkbookPart workbookPart,
            string sheetName)
        {
            DefinedNames names = workbookPart.Workbook.GetFirstChild<DefinedNames>();
            if (names == null)
            {
                return false;
            }

            string prefix = "'" + (sheetName ?? string.Empty).Replace("'", "''") + "'!$";
            return names.Elements<DefinedName>().Count(name =>
                name.Name?.Value?.StartsWith("ZGS_ACTION_", StringComparison.Ordinal) == true &&
                name.Text?.StartsWith(prefix, StringComparison.Ordinal) == true) == 6;
        }

        private sealed class ManagedTableState
        {
            public ManagedTableState(
                string name,
                TableDefinitionPart part,
                int firstColumn,
                uint firstRow,
                int lastColumn,
                uint lastRow)
            {
                Name = name;
                Part = part;
                FirstColumn = firstColumn;
                FirstRow = firstRow;
                LastColumn = lastColumn;
                LastRow = lastRow;
            }

            public string Name { get; }
            public TableDefinitionPart Part { get; }
            public int FirstColumn { get; }
            public uint FirstRow { get; }
            public int LastColumn { get; }
            public uint LastRow { get; }
            public uint ManagedFirstRow => FirstRow > 1U ? FirstRow - 1U : FirstRow;
            public int ColumnCount => LastColumn - FirstColumn + 1;

            public bool ContainsManagedCell(int column, uint row)
            {
                return column >= FirstColumn &&
                       column <= LastColumn &&
                       row >= ManagedFirstRow &&
                       row <= LastRow;
            }
        }

        private sealed class ManagedTableTarget
        {
            public ManagedTableTarget(
                ManagedTableState generated,
                ManagedTableState source,
                int newTableRowOffset = 0)
            {
                Generated = generated ?? throw new ArgumentNullException(nameof(generated));
                Source = source;
                RowOffset = source == null
                    ? newTableRowOffset
                    : checked((int)((long)source.FirstRow - generated.FirstRow));
                if (RowOffset < 0)
                {
                    throw new InvalidDataException(
                        "Pipeline table '" + generated.Name +
                        "' moved above its generated header; refresh is unsafe.");
                }

                FirstColumn = source?.FirstColumn ?? generated.FirstColumn;
                LastColumn = checked(FirstColumn + generated.ColumnCount - 1);
                if (LastColumn > 16384)
                {
                    throw new InvalidDataException(
                        "Pipeline table '" + generated.Name +
                        "' exceeds the worksheet column limit.");
                }

                long firstRow = (long)generated.FirstRow + RowOffset;
                long lastRow = (long)generated.LastRow + RowOffset;
                if (firstRow > 1048576L || lastRow > 1048576L)
                {
                    throw new InvalidDataException(
                        "Pipeline table '" + generated.Name +
                        "' exceeds the worksheet row limit.");
                }

                FirstRow = (uint)firstRow;
                LastRow = (uint)lastRow;
                Placement = new ManagedTablePlacement(
                    FirstColumn,
                    FirstRow,
                    LastColumn,
                    generated.FirstColumn,
                    generated.FirstRow,
                    generated.LastColumn);
            }

            public ManagedTableState Generated { get; }
            public ManagedTableState Source { get; }
            public int RowOffset { get; }
            public int ColumnOffset => FirstColumn - Generated.FirstColumn;
            public int FirstColumn { get; }
            public uint FirstRow { get; }
            public int LastColumn { get; }
            public uint LastRow { get; }
            public uint ManagedFirstRow => FirstRow > 1U ? FirstRow - 1U : FirstRow;
            public ManagedTablePlacement Placement { get; }

            public bool ContainsManagedCell(int column, uint row)
            {
                return column >= FirstColumn &&
                       column <= LastColumn &&
                       row >= ManagedFirstRow &&
                       row <= LastRow;
            }

            public bool Intersects(ManagedTableTarget other)
            {
                return FirstColumn <= other.LastColumn &&
                       LastColumn >= other.FirstColumn &&
                       ManagedFirstRow <= other.LastRow &&
                       LastRow >= other.ManagedFirstRow;
            }
        }

        private static List<ManagedTableState> ManagedTableStates(
            WorksheetPart worksheetPart)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<ManagedTableState>();
            foreach (TableDefinitionPart tablePart in worksheetPart.TableDefinitionParts)
            {
                Table table = tablePart.Table;
                string name = table?.Name?.Value ?? table?.DisplayName?.Value;
                if (string.IsNullOrEmpty(name) || !names.Add(name))
                {
                    throw new InvalidDataException(
                        "Worksheet contains an invalid or duplicate pipeline table.");
                }

                ParseRange(
                    table.Reference?.Value,
                    out int firstColumn,
                    out uint firstRow,
                    out int lastColumn,
                    out uint lastRow);
                if (firstColumn < 1 || lastColumn > 16384 ||
                    firstRow < 1U || lastRow > 1048576U ||
                    lastRow < firstRow ||
                    (ulong)lastRow - firstRow >
                    (ulong)XlsxWorkbookLimits.DefaultRowsPerSheet)
                {
                    throw new InvalidDataException(
                        "CONFIG_WORKBOOK_TABLE_RANGE_LIMIT: " + name);
                }

                result.Add(new ManagedTableState(
                    name,
                    tablePart,
                    firstColumn,
                    firstRow,
                    lastColumn,
                    lastRow));
            }

            return result;
        }

        private static string LogicalTableName(string name)
        {
            int separator = name?.LastIndexOf('_') ?? -1;
            if (separator <= 0 || separator == name.Length - 1 ||
                !uint.TryParse(
                    name.Substring(separator + 1),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out _))
            {
                return name ?? string.Empty;
            }

            return name.Substring(0, separator);
        }
    }
}
