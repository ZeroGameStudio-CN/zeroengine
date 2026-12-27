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
        private sealed class ManagedRange
        {
            private ManagedRange(
                int firstColumn,
                uint firstRow,
                int lastColumn,
                uint lastRow)
            {
                FirstColumn = firstColumn;
                FirstRow = firstRow;
                LastColumn = lastColumn;
                LastRow = lastRow;
            }

            private int FirstColumn { get; }
            private uint FirstRow { get; }
            private int LastColumn { get; }
            private uint LastRow { get; }

            public static ManagedRange FromTable(Table table)
            {
                if (table == null)
                {
                    throw new InvalidDataException("Pipeline table is invalid.");
                }

                ParseRange(
                    table.Reference?.Value,
                    out int firstColumn,
                    out uint firstRow,
                    out int lastColumn,
                    out uint lastRow);
                return new ManagedRange(
                    firstColumn,
                    firstRow > 1U ? firstRow - 1U : firstRow,
                    lastColumn,
                    lastRow);
            }

            public bool Contains(int column, uint row)
            {
                return column >= FirstColumn &&
                       column <= LastColumn &&
                       row >= FirstRow &&
                       row <= LastRow;
            }
        }

        private sealed class ManagedTablePlacement
        {
            public ManagedTablePlacement(
                int sourceFirstColumn,
                uint sourceFirstRow,
                int sourceLastColumn,
                int generatedFirstColumn,
                uint generatedFirstRow,
                int generatedLastColumn)
            {
                SourceFirstColumn = sourceFirstColumn;
                SourceFirstRow = sourceFirstRow;
                SourceLastColumn = sourceLastColumn;
                GeneratedFirstColumn = generatedFirstColumn;
                GeneratedFirstRow = generatedFirstRow;
                GeneratedLastColumn = generatedLastColumn;
            }

            private int SourceFirstColumn { get; }
            private uint SourceFirstRow { get; }
            private int SourceLastColumn { get; }
            private int GeneratedFirstColumn { get; }
            private uint GeneratedFirstRow { get; }
            private int GeneratedLastColumn { get; }
            private uint SourceDataFirstRow => SourceFirstRow + 1U;
            private uint GeneratedDataFirstRow => GeneratedFirstRow + 1U;

            public bool ContainsGeneratedValidation(
                int firstColumn,
                uint firstRow,
                int lastColumn,
                uint lastRow)
            {
                return firstColumn >= GeneratedFirstColumn &&
                       lastColumn <= GeneratedLastColumn &&
                       firstRow == GeneratedDataFirstRow &&
                       lastRow == 1048576U;
            }

            public bool ContainsSourceValidation(
                int firstColumn,
                uint firstRow,
                int lastColumn,
                uint lastRow)
            {
                return firstColumn >= SourceFirstColumn &&
                       lastColumn <= SourceLastColumn &&
                       firstRow == SourceDataFirstRow &&
                       lastRow == 1048576U;
            }

            public string MapGeneratedRange(
                int firstColumn,
                int lastColumn)
            {
                int columnOffset = SourceFirstColumn - GeneratedFirstColumn;
                return RangeReference(
                    firstColumn + columnOffset,
                    SourceDataFirstRow,
                    lastColumn + columnOffset,
                    1048576U);
            }

            public string MapGeneratedFormula(string formula)
            {
                if (string.IsNullOrEmpty(formula))
                {
                    return formula;
                }

                int columnOffset = SourceFirstColumn - GeneratedFirstColumn;
                string mapped = formula;
                for (int column = GeneratedLastColumn;
                     column >= GeneratedFirstColumn;
                     column--)
                {
                    mapped = mapped.Replace(
                        XlsxConfigWorkbookWriter.ColumnName(column) + GeneratedDataFirstRow.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        XlsxConfigWorkbookWriter.ColumnName(column + columnOffset) + SourceDataFirstRow.ToString(
                            System.Globalization.CultureInfo.InvariantCulture));
                }

                return mapped;
            }
        }

        private static void MergeManagedDataValidations(
            WorksheetPart sourceSheet,
            WorksheetPart generatedSheet,
            IReadOnlyList<ManagedTablePlacement> sourcePlacements,
            IReadOnlyList<ManagedTablePlacement> targetPlacements)
        {
            DataValidations sourceContainer =
                sourceSheet.Worksheet.Elements<DataValidations>().SingleOrDefault();
            DataValidations generatedContainer =
                generatedSheet.Worksheet.Elements<DataValidations>().SingleOrDefault();
            var retained = new List<DataValidation>();
            if (sourceContainer != null)
            {
                retained.AddRange(sourceContainer.Elements<DataValidation>()
                    .Where(validation => !IsPipelineValidation(
                        validation,
                        sourcePlacements))
                    .Select(validation => (DataValidation)validation.CloneNode(true)));
            }

            var mapped = new List<DataValidation>();
            if (generatedContainer != null)
            {
                foreach (DataValidation validation in
                         generatedContainer.Elements<DataValidation>())
                {
                    mapped.Add(MapGeneratedValidation(validation, targetPlacements));
                }
            }

            if (sourceContainer == null && retained.Count == 0 && mapped.Count == 0)
            {
                return;
            }

            if (sourceContainer == null)
            {
                sourceContainer = new DataValidations();
                // Excel requires validations before print/page settings as well as tables.
                sourceSheet.Worksheet.AddChild(sourceContainer, true);
            }
            else
            {
                sourceContainer.Remove();
                sourceSheet.Worksheet.AddChild(sourceContainer, true);
                sourceContainer.RemoveAllChildren<DataValidation>();
            }

            foreach (DataValidation validation in retained.Concat(mapped))
            {
                sourceContainer.Append(validation);
            }

            sourceContainer.Count = (uint)(retained.Count + mapped.Count);
            if (!sourceContainer.ChildElements.Any())
            {
                sourceSheet.Worksheet.RemoveChild(sourceContainer);
            }
        }

        private static bool IsPipelineValidation(
            DataValidation validation,
            IReadOnlyList<ManagedTablePlacement> placements)
        {
            string references = validation.SequenceOfReferences?.InnerText;
            if (string.IsNullOrWhiteSpace(references))
            {
                return false;
            }

            string[] ranges = references.Split(
                new[] { ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            return ranges.Length != 0 && ranges.All(reference =>
            {
                try
                {
                    ParseRange(
                        reference,
                        out int firstColumn,
                        out uint firstRow,
                        out int lastColumn,
                        out uint lastRow);
                    return placements.Any(placement => placement.ContainsSourceValidation(
                        firstColumn,
                        firstRow,
                        lastColumn,
                        lastRow));
                }
                catch (InvalidDataException)
                {
                    return false;
                }
            });
        }

        private static DataValidation MapGeneratedValidation(
            DataValidation validation,
            IReadOnlyList<ManagedTablePlacement> placements)
        {
            DataValidation result = (DataValidation)validation.CloneNode(true);
            string references = validation.SequenceOfReferences?.InnerText;
            if (string.IsNullOrWhiteSpace(references))
            {
                throw new InvalidDataException(
                    "Pipeline data validation is missing its cell range.");
            }

            string[] ranges = references.Split(
                new[] { ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            ManagedTablePlacement formulaPlacement = null;
            var mapped = new List<string>();
            foreach (string reference in ranges)
            {
                ParseRange(
                    reference,
                    out int firstColumn,
                    out uint firstRow,
                    out int lastColumn,
                    out uint lastRow);
                ManagedTablePlacement placement = placements.SingleOrDefault(value =>
                    value.ContainsGeneratedValidation(
                        firstColumn,
                        firstRow,
                        lastColumn,
                        lastRow));
                if (placement == null)
                {
                    throw new InvalidDataException(
                        "Pipeline data validation is outside a managed table range.");
                }

                formulaPlacement = formulaPlacement ?? placement;
                if (!ReferenceEquals(formulaPlacement, placement))
                {
                    throw new InvalidDataException(
                        "Pipeline data validation cannot span managed tables.");
                }

                mapped.Add(placement.MapGeneratedRange(firstColumn, lastColumn));
            }

            result.SequenceOfReferences.InnerText = string.Join(" ", mapped);
            if (result.Formula1 != null)
            {
                result.Formula1.Text = formulaPlacement.MapGeneratedFormula(
                    result.Formula1.Text);
            }

            if (result.Formula2 != null)
            {
                result.Formula2.Text = formulaPlacement.MapGeneratedFormula(
                    result.Formula2.Text);
            }

            return result;
        }

        private static byte[] ReadVbaProject(WorkbookPart workbookPart)
        {
            VbaProjectPart vbaPart = workbookPart.VbaProjectPart;
            if (vbaPart == null)
            {
                return null;
            }

            using (Stream stream = vbaPart.GetStream(FileMode.Open, FileAccess.Read))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                return copy.ToArray();
            }
        }

        private static void RemapGeneratedStyleIndexes(
            WorkbookPart sourcePart,
            WorkbookPart generatedPart)
        {
            Stylesheet sourceStyles = sourcePart.WorkbookStylesPart?.Stylesheet;
            Stylesheet generatedStyles = generatedPart.WorkbookStylesPart?.Stylesheet;
            if (sourceStyles?.Fonts == null ||
                sourceStyles.Fills == null ||
                sourceStyles.Borders == null ||
                sourceStyles.CellStyleFormats == null ||
                sourceStyles.CellFormats == null ||
                generatedStyles?.Fonts == null ||
                generatedStyles.Fills == null ||
                generatedStyles.Borders == null ||
                generatedStyles.CellStyleFormats == null ||
                generatedStyles.CellFormats == null)
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED");
            }

            uint[] fontMap = MergeIndexedStyleElements<Font>(
                sourceStyles.Fonts,
                generatedStyles.Fonts);
            uint[] fillMap = MergeIndexedStyleElements<Fill>(
                sourceStyles.Fills,
                generatedStyles.Fills);
            uint[] borderMap = MergeIndexedStyleElements<Border>(
                sourceStyles.Borders,
                generatedStyles.Borders);

            List<CellFormat> generatedStyleFormats = generatedStyles.CellStyleFormats
                .Elements<CellFormat>().ToList();
            if (generatedStyleFormats.Count != 1 ||
                !sourceStyles.CellStyleFormats.Elements<CellFormat>().Any())
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED: cellStyleXfs");
            }
            uint[] styleFormatMap = { 0U };

            List<CellFormat> generatedFormats = generatedStyles.CellFormats
                .Elements<CellFormat>().ToList();
            var formatMap = new uint[generatedFormats.Count];
            for (int index = 0; index < generatedFormats.Count; index++)
            {
                CellFormat format = (CellFormat)generatedFormats[index].CloneNode(true);
                RemapStyleDependencies(
                    sourceStyles,
                    generatedStyles,
                    format,
                    fontMap,
                    fillMap,
                    borderMap);
                uint generatedStyleFormat = generatedFormats[index].FormatId?.Value ?? 0U;
                if (generatedStyleFormat >= styleFormatMap.Length)
                {
                    throw new InvalidDataException(
                        "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED: xfId=" +
                        generatedStyleFormat);
                }

                format.FormatId = styleFormatMap[generatedStyleFormat];
                formatMap[index] = FindOrAppendStyleElement(
                    sourceStyles.CellFormats,
                    format);
            }
            SetStyleCollectionCount(sourceStyles.CellFormats);

            var usedStyleIndexes = new HashSet<uint>(
                generatedPart.WorksheetParts
                    .SelectMany(sheet => sheet.Worksheet.Descendants<Cell>())
                    .Select(cell => cell.StyleIndex?.Value ?? 0U));
            foreach (uint index in usedStyleIndexes)
            {
                if (index >= formatMap.Length)
                {
                    throw new InvalidDataException(
                        "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED: " + index);
                }
            }

            foreach (Cell cell in generatedPart.WorksheetParts
                         .SelectMany(sheet => sheet.Worksheet.Descendants<Cell>()))
            {
                uint generatedIndex = cell.StyleIndex?.Value ?? 0U;
                uint sourceIndex = formatMap[generatedIndex];
                if (cell.StyleIndex != null || sourceIndex != 0U)
                {
                    cell.StyleIndex = sourceIndex;
                }
            }

            sourcePart.WorkbookStylesPart.Stylesheet.Save();
        }

        private static uint[] MergeIndexedStyleElements<T>(
            OpenXmlCompositeElement source,
            OpenXmlCompositeElement generated)
            where T : OpenXmlElement
        {
            List<T> generatedElements = generated.Elements<T>().ToList();
            var result = new uint[generatedElements.Count];
            for (int index = 0; index < generatedElements.Count; index++)
            {
                result[index] = FindOrAppendStyleElement(
                    source,
                    (T)generatedElements[index].CloneNode(true));
            }

            SetStyleCollectionCount(source);
            return result;
        }

        private static uint FindOrAppendStyleElement<T>(
            OpenXmlCompositeElement source,
            T candidate)
            where T : OpenXmlElement
        {
            string identity = StyleElementIdentity(candidate);
            List<T> existing = source.Elements<T>().ToList();
            for (int index = 0; index < existing.Count; index++)
            {
                if (string.Equals(
                        StyleElementIdentity(existing[index]),
                        identity,
                        StringComparison.Ordinal))
                {
                    return (uint)index;
                }
            }

            source.Append(candidate);
            return (uint)existing.Count;
        }

        private static void RemapStyleDependencies(
            Stylesheet sourceStyles,
            Stylesheet generatedStyles,
            CellFormat format,
            IReadOnlyList<uint> fontMap,
            IReadOnlyList<uint> fillMap,
            IReadOnlyList<uint> borderMap)
        {
            if (format.FontId != null)
            {
                format.FontId = MappedStyleIndex(format.FontId.Value, fontMap, "font");
            }
            if (format.FillId != null)
            {
                format.FillId = MappedStyleIndex(format.FillId.Value, fillMap, "fill");
            }
            if (format.BorderId != null)
            {
                format.BorderId = MappedStyleIndex(format.BorderId.Value, borderMap, "border");
            }
            if (format.NumberFormatId != null)
            {
                format.NumberFormatId = MergeNumberFormat(
                    sourceStyles,
                    generatedStyles,
                    format.NumberFormatId.Value);
            }
        }

        private static uint MappedStyleIndex(
            uint generatedIndex,
            IReadOnlyList<uint> map,
            string kind)
        {
            if (generatedIndex >= map.Count)
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED: " + kind + "=" +
                    generatedIndex);
            }

            return map[(int)generatedIndex];
        }

        private static uint MergeNumberFormat(
            Stylesheet sourceStyles,
            Stylesheet generatedStyles,
            uint generatedId)
        {
            if (generatedId < 164U)
            {
                return generatedId;
            }

            NumberingFormat generated = generatedStyles.NumberingFormats?
                .Elements<NumberingFormat>()
                .SingleOrDefault(value => value.NumberFormatId?.Value == generatedId);
            if (generated?.FormatCode?.Value == null)
            {
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_STYLE_INDEX_FIDELITY_FAILED: numFmt=" + generatedId);
            }

            NumberingFormats sourceFormats = sourceStyles.NumberingFormats;
            if (sourceFormats == null)
            {
                sourceFormats = new NumberingFormats();
                sourceStyles.InsertAt(sourceFormats, 0);
            }

            NumberingFormat existing = sourceFormats.Elements<NumberingFormat>()
                .FirstOrDefault(value => string.Equals(
                    value.FormatCode?.Value,
                    generated.FormatCode.Value,
                    StringComparison.Ordinal));
            if (existing?.NumberFormatId != null)
            {
                return existing.NumberFormatId.Value;
            }

            var used = new HashSet<uint>(sourceFormats.Elements<NumberingFormat>()
                .Where(value => value.NumberFormatId != null)
                .Select(value => value.NumberFormatId.Value));
            uint nextId = 164U;
            while (used.Contains(nextId))
            {
                nextId++;
            }

            var appended = (NumberingFormat)generated.CloneNode(true);
            appended.NumberFormatId = nextId;
            sourceFormats.Append(appended);
            sourceFormats.Count = (uint)sourceFormats.ChildElements.Count;
            return nextId;
        }

        private static void SetStyleCollectionCount(OpenXmlCompositeElement collection)
        {
            uint count = (uint)collection.ChildElements.Count;
            switch (collection)
            {
                case Fonts fonts:
                    fonts.Count = count;
                    break;
                case Fills fills:
                    fills.Count = count;
                    break;
                case Borders borders:
                    borders.Count = count;
                    break;
                case CellStyleFormats styleFormats:
                    styleFormats.Count = count;
                    break;
                case CellFormats cellFormats:
                    cellFormats.Count = count;
                    break;
            }
        }

        private static string StyleElementIdentity(OpenXmlElement element)
        {
            var builder = new StringBuilder();
            AppendStyleElementIdentity(builder, element);
            return builder.ToString();
        }

        private static void AppendStyleElementIdentity(
            StringBuilder builder,
            OpenXmlElement element)
        {
            builder.Append('<').Append(element.LocalName);
            foreach (OpenXmlAttribute attribute in element.GetAttributes()
                         .OrderBy(value => value.NamespaceUri, StringComparer.Ordinal)
                         .ThenBy(value => value.LocalName, StringComparer.Ordinal))
            {
                builder.Append('|')
                    .Append(attribute.NamespaceUri)
                    .Append(':')
                    .Append(attribute.LocalName)
                    .Append('=')
                    .Append(attribute.Value);
            }
            builder.Append('>');
            foreach (OpenXmlElement child in element.ChildElements)
            {
                AppendStyleElementIdentity(builder, child);
            }
            if (!element.HasChildren && !string.IsNullOrEmpty(element.InnerText))
            {
                builder.Append(element.InnerText);
            }
            builder.Append("</").Append(element.LocalName).Append('>');
        }
    }
}
