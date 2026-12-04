using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZeroGameStudio.ConfigPipeline
{
    public static partial class ConfigSchemaParser
    {
        private static void ValidatePresetContracts(ConfigSchemaNode root)
        {
            var roots = root.Properties.ToDictionary(
                property => property.Name,
                property => property.Schema,
                StringComparer.Ordinal);
            foreach (ConfigSchemaProperty rootProperty in root.Properties)
            {
                ConfigSchemaNode array = rootProperty.Schema;
                string path = "$/properties/" + rootProperty.Name;
                if (array.PresetType != null)
                {
                    RequirePresetArray(array, path);
                }

                if (array.PresetSource != null)
                {
                    ValidatePresetInstanceArray(array, path, roots);
                }

                ValidateTypedPresetReferences(array, path, roots, array.PresetType != null);
            }
        }

        private static void ValidatePresetInstanceArray(
            ConfigSchemaNode instanceArray,
            string path,
            IReadOnlyDictionary<string, ConfigSchemaNode> roots)
        {
            RequirePresetArray(instanceArray, path);
            const string prefix = "#/properties/";
            if (!instanceArray.PresetSource.StartsWith(prefix, StringComparison.Ordinal) ||
                instanceArray.PresetSource.Substring(prefix.Length).IndexOf('/') >= 0)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_SOURCE_PATH_INVALID",
                    path,
                    "Preset sources must name one top-level array as #/properties/<name>.");
            }

            string sourceName = instanceArray.PresetSource.Substring(prefix.Length);
            if (!roots.TryGetValue(sourceName, out ConfigSchemaNode presetArray) ||
                string.IsNullOrEmpty(presetArray.PresetType))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_SOURCE_MISSING",
                    path,
                    "Preset source must resolve to an array declaring x-zgs-preset-type.");
            }

            RequirePresetArray(presetArray, "$/properties/" + sourceName);
            if (presetArray.PresetSource != null)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_CHAIN_FORBIDDEN",
                    path,
                    "Preset sources cannot inherit from another preset source.");
            }

            ConfigSchemaProperty reference = instanceArray.Items.Properties.SingleOrDefault(
                property => property.Name == instanceArray.PresetReferenceField);
            ConfigSchemaProperty primaryKey = presetArray.Items.Properties.SingleOrDefault(
                property => property.Schema.PrimaryKey);
            string expectedReference = instanceArray.PresetSource +
                                       "/items/properties/" +
                                       primaryKey.Name;
            if (reference == null ||
                reference.Schema.Type != ConfigSchemaType.String ||
                !string.Equals(reference.Schema.PresetType, presetArray.PresetType, StringComparison.Ordinal) ||
                !string.Equals(reference.Schema.ReferencePath, expectedReference, StringComparison.Ordinal))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_REFERENCE_INVALID",
                    path,
                    "Preset reference field must be a typed x-zgs-ref to the source primary key.");
            }

            foreach (ConfigSchemaProperty instanceProperty in instanceArray.Items.Properties)
            {
                ConfigSchemaProperty presetProperty = presetArray.Items.Properties.SingleOrDefault(
                    property => property.Name == instanceProperty.Name);
                if (presetProperty == null || instanceProperty.Name == instanceArray.PresetReferenceField)
                {
                    continue;
                }

                if (!ArePresetTypesCompatible(instanceProperty.Schema, presetProperty.Schema))
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_PRESET_FIELD_TYPE_MISMATCH",
                        path + "/items/properties/" + instanceProperty.Name,
                        "Instance and preset fields must have compatible schema types.");
                }

                if (instanceProperty.Schema.Type == ConfigSchemaType.Array)
                {
                    ValidateOverrideModeField(
                        instanceArray.Items,
                        instanceProperty.Schema,
                        path + "/items/properties/" + instanceProperty.Name);
                }
            }
        }

        private static void ValidateTypedPresetReferences(
            ConfigSchemaNode node,
            string path,
            IReadOnlyDictionary<string, ConfigSchemaNode> roots,
            bool insidePreset)
        {
            if (node.Type == ConfigSchemaType.String && node.PresetType != null)
            {
                if (insidePreset)
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_PRESET_CHAIN_FORBIDDEN",
                        path,
                        "Preset definitions cannot reference another typed preset.");
                }

                const string prefix = "#/properties/";
                const string suffix = "/items/properties/";
                if (string.IsNullOrEmpty(node.ReferencePath) ||
                    !node.ReferencePath.StartsWith(prefix, StringComparison.Ordinal))
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_PRESET_REFERENCE_INVALID",
                        path,
                        "Typed preset references require x-zgs-ref.");
                }

                int suffixIndex = node.ReferencePath.IndexOf(suffix, prefix.Length, StringComparison.Ordinal);
                string sourceName = suffixIndex < 0
                    ? string.Empty
                    : node.ReferencePath.Substring(prefix.Length, suffixIndex - prefix.Length);
                if (!roots.TryGetValue(sourceName, out ConfigSchemaNode source) ||
                    !string.Equals(source.PresetType, node.PresetType, StringComparison.Ordinal))
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_PRESET_REFERENCE_TYPE_MISMATCH",
                        path,
                        "Typed preset reference and target must declare the same x-zgs-preset-type.");
                }
            }

            foreach (ConfigSchemaProperty property in node.Properties)
            {
                ValidateTypedPresetReferences(
                    property.Schema,
                    path + "/properties/" + property.Name,
                    roots,
                    insidePreset);
            }

            if (node.Items != null)
            {
                ValidateTypedPresetReferences(node.Items, path + "/items", roots, insidePreset);
            }
        }

        private static void RequirePresetArray(ConfigSchemaNode array, string path)
        {
            if (array.Type != ConfigSchemaType.Array || array.Items?.Type != ConfigSchemaType.Object)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_ARRAY_INVALID",
                    path,
                    "Preset declarations require an array of objects.");
            }

            ConfigSchemaProperty[] primaryKeys = array.Items.Properties
                .Where(property => property.Schema.PrimaryKey)
                .ToArray();
            if (primaryKeys.Length != 1 || primaryKeys[0].Schema.Type != ConfigSchemaType.String)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_PRESET_PRIMARY_KEY_INVALID",
                    path,
                    "Preset arrays require exactly one string primary key.");
            }
        }

        private static bool ArePresetTypesCompatible(ConfigSchemaNode instance, ConfigSchemaNode preset)
        {
            if (instance.Type != preset.Type || instance.Nullable != preset.Nullable)
            {
                return false;
            }

            if (instance.Type == ConfigSchemaType.Array)
            {
                return ArePresetTypesCompatible(instance.Items, preset.Items);
            }

            if (instance.Type != ConfigSchemaType.Object)
            {
                return true;
            }

            foreach (ConfigSchemaProperty property in instance.Properties)
            {
                ConfigSchemaProperty presetProperty = preset.Properties.SingleOrDefault(
                    value => value.Name == property.Name);
                if (presetProperty != null &&
                    !ArePresetTypesCompatible(property.Schema, presetProperty.Schema))
                {
                    return false;
                }
            }

            return true;
        }

        private static void ValidateOverrideModeField(
            ConfigSchemaNode containingObject,
            ConfigSchemaNode collection,
            string path)
        {
            if (string.IsNullOrEmpty(collection.CollectionOverrideModeField))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_OVERRIDE_MODE_REQUIRED",
                    path,
                    "Shared preset collections require x-zgs-override-mode-field.");
            }

            ConfigSchemaProperty mode = containingObject.Properties.SingleOrDefault(
                property => property.Name == collection.CollectionOverrideModeField);
            if (mode == null || mode.Schema.Type != ConfigSchemaType.String)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_OVERRIDE_MODE_INVALID",
                    path,
                    "Collection override mode must name a sibling string field.");
            }

            string[] values = mode.Schema.EnumValues
                .OfType<ConfigStringNode>()
                .Select(value => value.Value)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            if (!values.SequenceEqual(new[] { "Inherit", "Replace" }))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_OVERRIDE_MODE_ENUM_INVALID",
                    path,
                    "Collection override mode enum must contain exactly Inherit and Replace.");
            }
        }

        private static void RejectUnknownKeywords(JObject source, string path)
        {
            foreach (JProperty property in source.Properties())
            {
                if (!SupportedKeywords.Contains(property.Name))
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_KEYWORD_UNSUPPORTED",
                        path + "/" + property.Name,
                        "Unsupported schema keyword '" + property.Name + "'.");
                }
            }
        }

        private static ConfigSchemaType ParseType(string value, string path)
        {
            switch (value)
            {
                case "object":
                    return ConfigSchemaType.Object;
                case "array":
                    return ConfigSchemaType.Array;
                case "string":
                    return ConfigSchemaType.String;
                case "integer":
                    return ConfigSchemaType.Integer;
                case "number":
                    return ConfigSchemaType.Number;
                case "boolean":
                    return ConfigSchemaType.Boolean;
                default:
                    throw new ConfigSchemaException(
                        "SCHEMA_TYPE_UNSUPPORTED",
                        path + "/type",
                        "Unsupported schema type '" + value + "'.");
            }
        }

        private static ConfigNumberType? ParseNumberType(
            JObject source,
            ConfigSchemaType type,
            string path)
        {
            if (type != ConfigSchemaType.Integer && type != ConfigSchemaType.Number)
            {
                if (source["x-zgs-number-type"] != null)
                {
                    throw new ConfigSchemaException(
                        "SCHEMA_NUMBER_TYPE_INVALID",
                        path,
                        "x-zgs-number-type is only valid on integer and number fields.");
                }

                return null;
            }

            if (type == ConfigSchemaType.Integer)
            {
                return null;
            }

            string value = RequireString(source, "x-zgs-number-type", path);
            if (value == "float32")
            {
                return ConfigNumberType.Float32;
            }

            if (value == "float64")
            {
                return ConfigNumberType.Float64;
            }

            throw new ConfigSchemaException(
                "SCHEMA_NUMBER_TYPE_INVALID",
                path + "/x-zgs-number-type",
                "Number type '" + value + "' does not match schema type '" +
                type.ToString().ToLowerInvariant() + "'.");
        }

        private static ConfigIntegerType? ParseIntegerType(
            JObject source,
            ConfigSchemaType type,
            string path)
        {
            if (type != ConfigSchemaType.Integer)
            {
                return null;
            }

            string value = RequireString(source, "x-zgs-number-type", path);
            if (value == "int32")
            {
                return ConfigIntegerType.Int32;
            }

            if (value == "int64")
            {
                return ConfigIntegerType.Int64;
            }

            throw new ConfigSchemaException(
                "SCHEMA_NUMBER_TYPE_INVALID",
                path + "/x-zgs-number-type",
                "Integer number type must be int32 or int64.");
        }

        private static ConfigFieldScope ParseScope(string value, string path)
        {
            switch (value)
            {
                case "shared":
                    return ConfigFieldScope.Shared;
                case "client":
                    return ConfigFieldScope.Client;
                case "server":
                    return ConfigFieldScope.Server;
                default:
                    throw new ConfigSchemaException(
                        "SCHEMA_SCOPE_INVALID",
                        path + "/x-zgs-scope",
                        "Scope must be shared, client, or server.");
            }
        }

        private static string RequireString(JObject source, string propertyName, string path)
        {
            if (!source.TryGetValue(propertyName, out JToken token))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_REQUIRED_KEYWORD_MISSING",
                    path,
                    "Missing required schema keyword '" + propertyName + "'.");
            }

            return RequireString(token, path + "/" + propertyName);
        }

        private static string RequireString(JToken token, string path)
        {
            if (token.Type != JTokenType.String || string.IsNullOrEmpty(token.Value<string>()))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_STRING_INVALID",
                    path,
                    "Expected a non-empty string.");
            }

            return token.Value<string>();
        }

        private static string OptionalString(JObject source, string propertyName, string path)
        {
            return source.TryGetValue(propertyName, out JToken token)
                ? RequireString(token, path + "/" + propertyName)
                : null;
        }

        private static bool OptionalBoolean(
            JObject source,
            string propertyName,
            bool fallback,
            string path)
        {
            if (!source.TryGetValue(propertyName, out JToken token))
            {
                return fallback;
            }

            if (token.Type != JTokenType.Boolean)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_BOOLEAN_INVALID",
                    path + "/" + propertyName,
                    "Expected a boolean.");
            }

            return token.Value<bool>();
        }

        private static int RequirePositiveInteger(JObject source, string propertyName, string path)
        {
            int? value = OptionalNonNegativeInteger(source, propertyName, path);
            if (!value.HasValue || value.Value <= 0)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_VERSION_INVALID",
                    path + "/" + propertyName,
                    "Schema version must be a positive integer.");
            }

            return value.Value;
        }

        private static int? OptionalNonNegativeInteger(
            JObject source,
            string propertyName,
            string path)
        {
            if (!source.TryGetValue(propertyName, out JToken token))
            {
                return null;
            }

            if (token.Type != JTokenType.Integer)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_INTEGER_INVALID",
                    path + "/" + propertyName,
                    "Expected a non-negative integer.");
            }

            long value = token.Value<long>();
            if (value < 0 || value > int.MaxValue)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_INTEGER_INVALID",
                    path + "/" + propertyName,
                    "Expected a non-negative int32 value.");
            }

            return (int)value;
        }

        private static double? OptionalFiniteNumber(
            JObject source,
            string propertyName,
            string path)
        {
            if (!source.TryGetValue(propertyName, out JToken token))
            {
                return null;
            }

            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
            {
                throw new ConfigSchemaException(
                    "SCHEMA_NUMBER_INVALID",
                    path + "/" + propertyName,
                    "Expected a finite number.");
            }

            double value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ConfigSchemaException(
                    "SCHEMA_NUMBER_INVALID",
                    path + "/" + propertyName,
                    "Expected a finite number.");
            }

            return value;
        }
    }
}
