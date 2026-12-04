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
        private static void EnsureManagedTargetsAreSafe(
            WorkbookPart sourcePart,
            WorksheetPart sourceSheet,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            for (int index = 0; index < targets.Count; index++)
            {
                for (int otherIndex = index + 1;
                     otherIndex < targets.Count;
                     otherIndex++)
                {
                    if (targets[index].Intersects(targets[otherIndex]))
                    {
                        throw new InvalidDataException(
                            "Pipeline table layout overlaps after Schema evolution: " +
                            targets[index].Generated.Name + ", " +
                            targets[otherIndex].Generated.Name);
                    }
                }
            }

            if (!targets.Any(HasNewManagedArea))
            {
                return;
            }

            EnsureDesignerDefinedNamesAreSafe(
                sourcePart,
                sourceSheet,
                targets);

            foreach (Cell cell in sourceSheet.Worksheet.Descendants<Cell>())
            {
                string reference = cell.CellReference?.Value;
                EnsureDesignerRangeIsSafe(reference, targets);
            }

            foreach (MergeCell merge in sourceSheet.Worksheet.Descendants<MergeCell>())
            {
                EnsureDesignerRangeIsSafe(merge.Reference?.Value, targets);
            }

            var existingPlacements = targets.Where(target => target.Source != null)
                .Select(target => new ManagedTablePlacement(
                    target.Source.FirstColumn,
                    target.Source.FirstRow,
                    target.Source.LastColumn,
                    target.Source.FirstColumn,
                    target.Source.FirstRow,
                    target.Source.LastColumn))
                .ToList();
            foreach (DataValidation validation in
                     sourceSheet.Worksheet.Descendants<DataValidation>())
            {
                if (IsPipelineValidation(validation, existingPlacements))
                {
                    continue;
                }

                EnsureDesignerRangesAreSafe(
                    validation.SequenceOfReferences?.InnerText,
                    targets);
            }

            foreach (Hyperlink hyperlink in sourceSheet.Worksheet.Descendants<Hyperlink>())
            {
                EnsureDesignerRangeIsSafe(hyperlink.Reference?.Value, targets);
            }

            foreach (ConditionalFormatting formatting in
                     sourceSheet.Worksheet.Elements<ConditionalFormatting>())
            {
                EnsureDesignerRangesAreSafe(
                    formatting.SequenceOfReferences?.InnerText,
                    targets);
            }

            foreach (AutoFilter autoFilter in sourceSheet.Worksheet.Descendants<AutoFilter>())
            {
                EnsureDesignerRangeIsSafe(autoFilter.Reference?.Value, targets);
            }

            foreach (PivotTablePart pivotPart in sourceSheet.PivotTableParts)
            {
                EnsureDesignerRangeIsSafe(
                    pivotPart.PivotTableDefinition?.Location?.Reference?.Value,
                    targets);
            }

            if ((sourceSheet.VmlDrawingParts.Any() ||
                 sourceSheet.Worksheet.Descendants<LegacyDrawing>().Any()) &&
                targets.Any(HasNewManagedArea))
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: legacy VML drawing");
            }

            DrawingsPart drawingsPart = sourceSheet.DrawingsPart;
            if (drawingsPart?.WorksheetDrawing == null)
            {
                return;
            }

            foreach (Xdr.TwoCellAnchor anchor in
                     drawingsPart.WorksheetDrawing.Descendants<Xdr.TwoCellAnchor>())
            {
                ParseDrawingMarker(
                    anchor.FromMarker,
                    out int fromColumn,
                    out uint fromRow);
                ParseDrawingMarker(
                    anchor.ToMarker,
                    out int toColumn,
                    out uint toRow);
                EnsureDesignerCoordinatesAreSafe(
                    Math.Min(fromColumn, toColumn),
                    Math.Min(fromRow, toRow),
                    Math.Max(fromColumn, toColumn),
                    Math.Max(fromRow, toRow),
                    "drawing",
                    targets);
            }

            if ((drawingsPart.WorksheetDrawing.Descendants<Xdr.OneCellAnchor>().Any() ||
                 drawingsPart.WorksheetDrawing.Descendants<Xdr.AbsoluteAnchor>().Any()) &&
                targets.Any(HasNewManagedArea))
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: drawing anchor");
            }
        }

        private static void EnsureDesignerDefinedNamesAreSafe(
            WorkbookPart workbookPart,
            WorksheetPart worksheetPart,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            DefinedNames definedNames =
                workbookPart.Workbook.GetFirstChild<DefinedNames>();
            if (definedNames == null)
            {
                return;
            }

            Sheet[] sheets = workbookPart.Workbook.Sheets.Elements<Sheet>().ToArray();
            string relationshipId = workbookPart.GetIdOfPart(worksheetPart);
            int sheetIndex = Array.FindIndex(
                sheets,
                sheet => string.Equals(
                    sheet.Id?.Value,
                    relationshipId,
                    StringComparison.Ordinal));
            if (sheetIndex < 0 || string.IsNullOrEmpty(sheets[sheetIndex].Name?.Value))
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: worksheet identity");
            }

            string sheetName = sheets[sheetIndex].Name.Value;
            string[] sheetNames = sheets
                .Select(sheet => sheet.Name?.Value ?? string.Empty)
                .ToArray();
            foreach (DefinedName definedName in definedNames.Elements<DefinedName>())
            {
                string name = definedName.Name?.Value ?? string.Empty;
                if (IsPipelineDefinedName(name) ||
                    name.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                EnsureDesignerDefinedNameIsSafe(
                    definedName,
                    name,
                    sheetName,
                    (uint)sheetIndex,
                    sheetNames,
                    targets);
            }
        }

        private static void EnsureDesignerDefinedNameIsSafe(
            DefinedName definedName,
            string name,
            string targetSheetName,
            uint targetSheetIndex,
            IReadOnlyList<string> sheetNames,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            string formula = definedName.Text?.Trim();
            bool localToTarget = definedName.LocalSheetId?.Value == targetSheetIndex;
            if (string.IsNullOrEmpty(formula))
            {
                if (localToTarget)
                {
                    ThrowDefinedNameLayoutConflict(name);
                }

                return;
            }

            if (formula[0] == '=')
            {
                formula = formula.Substring(1).TrimStart();
            }

            if (!TrySplitDefinedNameUnion(formula, out List<string> areas))
            {
                if (localToTarget || ReferencesTargetSheet(formula, targetSheetName))
                {
                    ThrowDefinedNameLayoutConflict(name);
                }

                return;
            }

            var unqualifiedAreas = new List<string>();
            bool explicitlyTargetsSheet = false;
            foreach (string area in areas)
            {
                if (!TryParseDefinedNameArea(
                        area,
                        out bool hasSheetQualifier,
                        out bool externalQualifier,
                        out string qualifiedSheet,
                        out string reference))
                {
                    if (localToTarget || ReferencesTargetSheet(area, targetSheetName))
                    {
                        ThrowDefinedNameLayoutConflict(name);
                    }

                    continue;
                }

                if (externalQualifier)
                {
                    continue;
                }

                if (!hasSheetQualifier)
                {
                    unqualifiedAreas.Add(reference);
                    continue;
                }

                if (!string.Equals(
                        qualifiedSheet,
                        targetSheetName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (QualifierIncludesTargetSheet(
                            qualifiedSheet,
                            targetSheetIndex,
                            sheetNames) ||
                        ReferencesTargetSheet(area, targetSheetName))
                    {
                        ThrowDefinedNameLayoutConflict(name);
                    }

                    continue;
                }

                explicitlyTargetsSheet = true;
                EnsureDesignerDefinedNameRangeIsSafe(
                    reference,
                    name,
                    targets);
            }

            foreach (string reference in unqualifiedAreas)
            {
                if (localToTarget)
                {
                    if (IsConstantDefinedNameFormula(reference))
                    {
                        continue;
                    }

                    EnsureDesignerDefinedNameRangeIsSafe(
                        reference,
                        name,
                        targets);
                }
                else if (explicitlyTargetsSheet)
                {
                    // A global union that mixes an explicit target sheet with an
                    // unqualified area is ambiguous. Preserve the source and fail closed.
                    ThrowDefinedNameLayoutConflict(name);
                }
            }
        }

        private static void EnsureDesignerDefinedNameRangeIsSafe(
            string reference,
            string name,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            try
            {
                ParseDesignerRange(
                    reference,
                    out int firstColumn,
                    out uint firstRow,
                    out int lastColumn,
                    out uint lastRow);
                EnsureDesignerCoordinatesAreSafe(
                    firstColumn,
                    firstRow,
                    lastColumn,
                    lastRow,
                    "defined name " + name,
                    targets);
            }
            catch (Exception exception) when (
                (exception is InvalidDataException || exception is OverflowException) &&
                !exception.Message.StartsWith(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: defined name ",
                    StringComparison.Ordinal))
            {
                ThrowDefinedNameLayoutConflict(name);
            }
        }

        private static bool TrySplitDefinedNameUnion(
            string formula,
            out List<string> areas)
        {
            areas = new List<string>();
            bool quoted = false;
            bool stringQuoted = false;
            int start = 0;
            for (int index = 0; index < formula.Length; index++)
            {
                if (!stringQuoted && formula[index] == '\'')
                {
                    if (quoted && index + 1 < formula.Length &&
                        formula[index + 1] == '\'')
                    {
                        index++;
                        continue;
                    }

                    quoted = !quoted;
                    continue;
                }

                if (!quoted && formula[index] == '"')
                {
                    if (stringQuoted && index + 1 < formula.Length &&
                        formula[index + 1] == '"')
                    {
                        index++;
                        continue;
                    }

                    stringQuoted = !stringQuoted;
                    continue;
                }

                if (!quoted && !stringQuoted && formula[index] == ',')
                {
                    string area = formula.Substring(start, index - start).Trim();
                    if (area.Length == 0)
                    {
                        return false;
                    }

                    areas.Add(area);
                    start = index + 1;
                }
            }

            if (quoted || stringQuoted)
            {
                return false;
            }

            string finalArea = formula.Substring(start).Trim();
            if (finalArea.Length == 0)
            {
                return false;
            }

            areas.Add(finalArea);
            return true;
        }

        private static bool TryParseDefinedNameArea(
            string area,
            out bool hasSheetQualifier,
            out bool externalQualifier,
            out string sheetName,
            out string reference)
        {
            hasSheetQualifier = false;
            externalQualifier = false;
            sheetName = null;
            reference = null;
            bool quoted = false;
            bool stringQuoted = false;
            int bang = -1;
            for (int index = 0; index < area.Length; index++)
            {
                if (!stringQuoted && area[index] == '\'')
                {
                    if (quoted && index + 1 < area.Length && area[index + 1] == '\'')
                    {
                        index++;
                        continue;
                    }

                    quoted = !quoted;
                }
                else if (!quoted && area[index] == '"')
                {
                    if (stringQuoted && index + 1 < area.Length &&
                        area[index + 1] == '"')
                    {
                        index++;
                        continue;
                    }

                    stringQuoted = !stringQuoted;
                }
                else if (!quoted && !stringQuoted && area[index] == '!')
                {
                    if (bang >= 0)
                    {
                        return false;
                    }

                    bang = index;
                }
            }

            if (quoted || stringQuoted)
            {
                return false;
            }

            if (bang < 0)
            {
                reference = area.Trim();
                return reference.Length != 0;
            }

            hasSheetQualifier = true;
            string qualifier = area.Substring(0, bang).Trim();
            reference = area.Substring(bang + 1).Trim();
            if (qualifier.Length == 0 || reference.Length == 0)
            {
                return false;
            }

            if (qualifier.IndexOf('[') >= 0 || qualifier.IndexOf(']') >= 0)
            {
                externalQualifier = true;
                return true;
            }

            if (qualifier[0] == '\'')
            {
                if (qualifier.Length < 2 || qualifier[qualifier.Length - 1] != '\'')
                {
                    return false;
                }

                string encodedSheetName = qualifier.Substring(
                    1,
                    qualifier.Length - 2);
                for (int index = 0; index < encodedSheetName.Length; index++)
                {
                    if (encodedSheetName[index] != '\'')
                    {
                        continue;
                    }

                    if (index + 1 >= encodedSheetName.Length ||
                        encodedSheetName[index + 1] != '\'')
                    {
                        return false;
                    }

                    index++;
                }

                sheetName = encodedSheetName.Replace("''", "'");
            }
            else
            {
                if (qualifier.IndexOf('\'') >= 0)
                {
                    return false;
                }

                sheetName = qualifier;
            }

            return sheetName.Length != 0;
        }

        private static bool ReferencesTargetSheet(string text, string sheetName)
        {
            string quoted = "'" + sheetName.Replace("'", "''") + "'!";
            if (text.IndexOf(quoted, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            string unquoted = sheetName + "!";
            int index = text.IndexOf(unquoted, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                if (index == 0 ||
                    (!char.IsLetterOrDigit(text[index - 1]) &&
                     text[index - 1] != '_' &&
                     text[index - 1] != '.' &&
                     text[index - 1] != ']'))
                {
                    return true;
                }

                index = text.IndexOf(
                    unquoted,
                    index + unquoted.Length,
                    StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static bool QualifierIncludesTargetSheet(
            string qualifier,
            uint targetSheetIndex,
            IReadOnlyList<string> sheetNames)
        {
            string[] endpoints = qualifier.Split(':');
            if (endpoints.Length != 2)
            {
                return false;
            }

            int firstIndex = IndexOfSheet(sheetNames, endpoints[0].Trim());
            int lastIndex = IndexOfSheet(sheetNames, endpoints[1].Trim());
            if (firstIndex < 0 || lastIndex < 0)
            {
                return false;
            }

            int minimum = Math.Min(firstIndex, lastIndex);
            int maximum = Math.Max(firstIndex, lastIndex);
            return targetSheetIndex >= minimum && targetSheetIndex <= maximum;
        }

        private static int IndexOfSheet(
            IReadOnlyList<string> sheetNames,
            string name)
        {
            for (int index = 0; index < sheetNames.Count; index++)
            {
                if (string.Equals(
                        sheetNames[index],
                        name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return -1;
        }

        private static bool IsConstantDefinedNameFormula(string formula)
        {
            string value = formula.Trim();
            return (value.Length >= 2 && value[0] == '"' &&
                    value[value.Length - 1] == '"') ||
                   bool.TryParse(value, out _) ||
                   double.TryParse(
                       value,
                       System.Globalization.NumberStyles.Float,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out _);
        }

        private static void ThrowDefinedNameLayoutConflict(string name)
        {
            throw new InvalidDataException(
                "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: defined name " + name);
        }

        private static void EnsureDesignerRangesAreSafe(
            string references,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            if (string.IsNullOrWhiteSpace(references))
            {
                return;
            }

            foreach (string reference in references.Split(
                         new[] { ' ' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                EnsureDesignerRangeIsSafe(reference, targets);
            }
        }

        private static void EnsureDesignerRangeIsSafe(
            string reference,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            ParseDesignerRange(
                reference,
                out int firstColumn,
                out uint firstRow,
                out int lastColumn,
                out uint lastRow);
            EnsureDesignerCoordinatesAreSafe(
                firstColumn,
                firstRow,
                lastColumn,
                lastRow,
                reference,
                targets);
        }

        private static void EnsureDesignerCoordinatesAreSafe(
            int firstColumn,
            uint firstRow,
            int lastColumn,
            uint lastRow,
            string description,
            IReadOnlyList<ManagedTableTarget> targets)
        {
            if (!targets.Any(target => IntersectsNewManagedArea(
                    target,
                    firstColumn,
                    firstRow,
                    lastColumn,
                    lastRow)))
            {
                return;
            }

            throw new InvalidDataException(
                "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: " + description);
        }

        private static bool HasNewManagedArea(ManagedTableTarget target)
        {
            ManagedTableState source = target.Source;
            return source == null ||
                   target.FirstColumn < source.FirstColumn ||
                   target.LastColumn > source.LastColumn ||
                   target.ManagedFirstRow < source.ManagedFirstRow ||
                   target.LastRow > source.LastRow;
        }

        private static void ParseDrawingMarker(
            Xdr.MarkerType marker,
            out int column,
            out uint row)
        {
            if (marker?.ColumnId == null || marker.RowId == null ||
                !int.TryParse(
                    marker.ColumnId.Text,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int zeroBasedColumn) ||
                !uint.TryParse(
                    marker.RowId.Text,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out uint zeroBasedRow) ||
                zeroBasedColumn < 0 || zeroBasedColumn >= 16384 ||
                zeroBasedRow >= 1048576U)
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: drawing anchor");
            }

            column = zeroBasedColumn + 1;
            row = zeroBasedRow + 1U;
        }

        private static bool IntersectsNewManagedArea(
            ManagedTableTarget target,
            int firstColumn,
            uint firstRow,
            int lastColumn,
            uint lastRow)
        {
            int overlapFirstColumn = Math.Max(firstColumn, target.FirstColumn);
            uint overlapFirstRow = Math.Max(firstRow, target.ManagedFirstRow);
            int overlapLastColumn = Math.Min(lastColumn, target.LastColumn);
            uint overlapLastRow = Math.Min(lastRow, target.LastRow);
            if (overlapFirstColumn > overlapLastColumn ||
                overlapFirstRow > overlapLastRow)
            {
                return false;
            }

            ManagedTableState source = target.Source;
            return source == null ||
                   overlapFirstColumn < source.FirstColumn ||
                   overlapLastColumn > source.LastColumn ||
                   overlapFirstRow < source.ManagedFirstRow ||
                   overlapLastRow > source.LastRow;
        }

        private static void ParseDesignerRange(
            string reference,
            out int firstColumn,
            out uint firstRow,
            out int lastColumn,
            out uint lastRow)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: range is missing");
            }

            string[] cells = reference.Replace("$", string.Empty).Split(':');
            if (cells.Length == 1)
            {
                firstColumn = lastColumn = ColumnOf(cells[0]);
                firstRow = lastRow = RowOf(cells[0]);
            }
            else if (cells.Length == 2)
            {
                firstColumn = ColumnOf(cells[0]);
                firstRow = RowOf(cells[0]);
                lastColumn = ColumnOf(cells[1]);
                lastRow = RowOf(cells[1]);
            }
            else
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: " + reference);
            }

            if (firstColumn > lastColumn || firstRow > lastRow)
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_MANAGED_LAYOUT_CONFLICT: " + reference);
            }
        }
    }
}
