using System.Linq;
using System.Text;
using NUnit.Framework;

namespace ZeroGameStudio.ConfigPipeline.Tests
{
    [Category("ZGS.ConfigPipeline.CoreContract")]
    public sealed class ReferenceValidatorTests
    {
        private const string SchemaJson =
            "{" +
            "\"$id\":\"zgs.sample.refs\"," +
            "\"x-zgs-schema-version\":1," +
            "\"type\":\"object\"," +
            "\"additionalProperties\":false," +
            "\"required\":[\"categories\",\"items\"]," +
            "\"properties\":{" +
            "\"categories\":{" +
            "\"type\":\"array\",\"items\":{" +
            "\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"id\"]," +
            "\"properties\":{\"id\":{\"type\":\"string\",\"x-zgs-primary-key\":true}}}}," +
            "\"items\":{" +
            "\"type\":\"array\",\"items\":{" +
            "\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"id\",\"categoryId\"]," +
            "\"properties\":{" +
            "\"id\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
            "\"categoryId\":{\"type\":\"string\",\"x-zgs-ref\":\"#/properties/categories/items/properties/id\"}" +
            "}}}}}";

        private const string CompositeSchemaJson =
            "{" +
            "\"$id\":\"zgs.sample.composite-refs\"," +
            "\"x-zgs-schema-version\":1," +
            "\"type\":\"object\"," +
            "\"additionalProperties\":false," +
            "\"required\":[\"aliases\"]," +
            "\"properties\":{" +
            "\"aliases\":{" +
            "\"type\":\"array\",\"items\":{" +
            "\"type\":\"object\",\"additionalProperties\":false," +
            "\"required\":[\"domain\",\"kind\",\"legacyId\",\"canonicalId\"]," +
            "\"properties\":{" +
            "\"domain\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
            "\"kind\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
            "\"legacyId\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
            "\"canonicalId\":{\"type\":\"string\"}" +
            "}}}}}";

        [Test]
        public void Validate_AcceptsExistingReference()
        {
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(SchemaJson));
            ConfigDocument document = Document("category.a");

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                document,
                new ConfigValidationContext("client"));

            Assert.That(diagnostics, Is.Empty);
        }

        [Test]
        public void Validate_RejectsDanglingReference()
        {
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(SchemaJson));
            ConfigDocument document = Document("category.missing");

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                document,
                new ConfigValidationContext("client"));

            Assert.That(
                diagnostics.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_REFERENCE_DANGLING"));
        }

        [Test]
        public void Validate_CompositePrimaryKey_AllowsRepeatedComponentsAndRejectsOnlyDuplicateTuple()
        {
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(CompositeSchemaJson));
            ConfigDocument document = CompositeDocument(includeDuplicateTuple: true);

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                document,
                new ConfigValidationContext("client"));

            ConfigDiagnostic[] duplicates = diagnostics
                .Where(diagnostic => diagnostic.Code == "CONFIG_PRIMARY_KEY_DUPLICATE")
                .ToArray();
            Assert.That(duplicates, Has.Length.EqualTo(1));
            Assert.That(duplicates[0].FieldPath, Is.EqualTo("$/aliases/2"));
            Assert.That(duplicates[0].Message, Does.Contain("domain='item'"));
            Assert.That(duplicates[0].Message, Does.Contain("legacyId='legacy.a'"));
        }

        [Test]
        public void Validate_ReferenceToCompositeComponent_IsRejectedAsAmbiguous()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.composite-ref-target\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"aliases\",\"requests\"],\"properties\":{" +
                "\"aliases\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"domain\",\"legacyId\"]," +
                "\"properties\":{" +
                "\"domain\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
                "\"legacyId\":{\"type\":\"string\",\"x-zgs-primary-key\":true}}}}," +
                "\"requests\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"domain\"],\"properties\":{" +
                "\"domain\":{\"type\":\"string\",\"x-zgs-ref\":" +
                "\"#/properties/aliases/items/properties/domain\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var document = new ConfigDocument(
                "sample.composite-ref-target",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("aliases", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("domain", new ConfigStringNode("item")),
                            new ConfigProperty("legacyId", new ConfigStringNode("legacy.a"))
                        })
                    })),
                    new ConfigProperty("requests", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("domain", new ConfigStringNode("item"))
                        })
                    }))
                }));

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                document,
                new ConfigValidationContext("client"));

            Assert.That(
                diagnostics.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_REFERENCE_TARGET_INVALID"));
        }

        [Test]
        public void Validate_NormalizedDocument_SkipsAuthoringOnlyPrimaryKey()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.authoring-pk\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"entries\"],\"properties\":{" +
                "\"entries\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"authorId\",\"order\",\"value\"]," +
                "\"properties\":{" +
                "\"authorId\":{\"type\":\"string\",\"x-zgs-primary-key\":true,\"x-zgs-authoring-only\":true}," +
                "\"order\":{\"type\":\"integer\",\"x-zgs-number-type\":\"int32\",\"x-zgs-authoring-only\":true}," +
                "\"value\":{\"type\":\"string\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var source = new ConfigDocument(
                "sample.authoring-pk",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("entries", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("authorId", new ConfigStringNode("row.1")),
                            new ConfigProperty("order", new ConfigIntegerNode(1)),
                            new ConfigProperty("value", new ConfigStringNode("alpha"))
                        }),
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("authorId", new ConfigStringNode("row.2")),
                            new ConfigProperty("order", new ConfigIntegerNode(2)),
                            new ConfigProperty("value", new ConfigStringNode("beta"))
                        })
                    }))
                }));

            ConfigNormalizationResult normalized = ConfigSchemaNormalizer.Normalize(source, schema, "client");
            Assert.That(normalized.IsValid, Is.True);

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                normalized.Document,
                new ConfigValidationContext("client"));

            Assert.That(diagnostics, Is.Empty);
        }

        [Test]
        public void Validate_AuthoringDocument_StillRejectsDuplicateAuthoringOnlyPrimaryKeyWhenPresent()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.authoring-pk-dup\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"entries\"],\"properties\":{" +
                "\"entries\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"authorId\",\"value\"]," +
                "\"properties\":{" +
                "\"authorId\":{\"type\":\"string\",\"x-zgs-primary-key\":true,\"x-zgs-authoring-only\":true}," +
                "\"value\":{\"type\":\"string\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var source = new ConfigDocument(
                "sample.authoring-pk-dup",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("entries", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("authorId", new ConfigStringNode("row.1")),
                            new ConfigProperty("value", new ConfigStringNode("alpha"))
                        }),
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("authorId", new ConfigStringNode("row.1")),
                            new ConfigProperty("value", new ConfigStringNode("beta"))
                        })
                    }))
                }));

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                source,
                new ConfigValidationContext("client"));

            Assert.That(
                diagnostics.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_PRIMARY_KEY_DUPLICATE"));
        }

        [Test]
        public void Validate_ScopedPrimaryKey_SkippedWhenExcludedByTargetScopeAndEnforcedWhenIncluded()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.scoped-pk\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"rules\"],\"properties\":{" +
                "\"rules\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"serverRuleId\",\"label\"]," +
                "\"properties\":{" +
                "\"serverRuleId\":{\"type\":\"string\",\"x-zgs-primary-key\":true,\"x-zgs-scope\":\"server\"}," +
                "\"label\":{\"type\":\"string\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var source = new ConfigDocument(
                "sample.scoped-pk",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("rules", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("serverRuleId", new ConfigStringNode("rule.1")),
                            new ConfigProperty("label", new ConfigStringNode("first"))
                        })
                    }))
                }));

            ConfigNormalizationResult clientNormalized = ConfigSchemaNormalizer.Normalize(source, schema, "client");
            Assert.That(clientNormalized.IsValid, Is.True);
            Assert.That(
                new ConfigReferenceValidator(schema).Validate(
                    clientNormalized.Document,
                    new ConfigValidationContext("client")),
                Is.Empty);

            var serverDiagnosticsOnClientDoc = new ConfigReferenceValidator(schema).Validate(
                clientNormalized.Document,
                new ConfigValidationContext("server"));
            Assert.That(
                serverDiagnosticsOnClientDoc.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_PRIMARY_KEY_MISSING"));
        }

        [Test]
        public void Validate_CompositePrimaryKey_WithExcludedComponent_SkipsExcludedButStillRequiresActiveComponent()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.scoped-composite-pk\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"rows\"],\"properties\":{" +
                "\"rows\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"id\",\"serverShard\"]," +
                "\"properties\":{" +
                "\"id\":{\"type\":\"string\",\"x-zgs-primary-key\":true}," +
                "\"serverShard\":{\"type\":\"string\",\"x-zgs-primary-key\":true,\"x-zgs-scope\":\"server\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var clientValidDoc = new ConfigDocument(
                "sample.scoped-composite-pk",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("rows", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[] { new ConfigProperty("id", new ConfigStringNode("row.a")) }),
                        new ConfigObjectNode(new[] { new ConfigProperty("id", new ConfigStringNode("row.a")) })
                    }))
                }));

            Assert.That(
                new ConfigReferenceValidator(schema).Validate(
                    clientValidDoc,
                    new ConfigValidationContext("client")),
                Is.Empty);

            var clientMissingActiveDoc = new ConfigDocument(
                "sample.scoped-composite-pk",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("rows", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(System.Array.Empty<ConfigProperty>())
                    }))
                }));

            var missingDiagnostics = new ConfigReferenceValidator(schema).Validate(
                clientMissingActiveDoc,
                new ConfigValidationContext("client"));
            Assert.That(
                missingDiagnostics.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_PRIMARY_KEY_MISSING"));
        }

        [Test]
        public void Validate_ReferenceToStrippedAuthoringOnlyPrimaryKey_RemainsRejected()
        {
            const string schemaJson =
                "{\"$id\":\"zgs.sample.ref-authoring-pk\",\"x-zgs-schema-version\":1," +
                "\"type\":\"object\",\"additionalProperties\":false," +
                "\"required\":[\"entries\",\"links\"],\"properties\":{" +
                "\"entries\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"authorId\",\"value\"]," +
                "\"properties\":{" +
                "\"authorId\":{\"type\":\"string\",\"x-zgs-primary-key\":true,\"x-zgs-authoring-only\":true}," +
                "\"value\":{\"type\":\"string\"}}}}," +
                "\"links\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
                "\"additionalProperties\":false,\"required\":[\"targetAuthorId\"]," +
                "\"properties\":{" +
                "\"targetAuthorId\":{\"type\":\"string\",\"x-zgs-ref\":" +
                "\"#/properties/entries/items/properties/authorId\"}}}}}}";
            ConfigSchema schema = ConfigSchemaParser.Parse(Encoding.UTF8.GetBytes(schemaJson));
            var source = new ConfigDocument(
                "sample.ref-authoring-pk",
                schema.SchemaId,
                schema.SchemaVersion,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("entries", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("authorId", new ConfigStringNode("row.1")),
                            new ConfigProperty("value", new ConfigStringNode("alpha"))
                        })
                    })),
                    new ConfigProperty("links", new ConfigArrayNode(new ConfigNode[]
                    {
                        new ConfigObjectNode(new[]
                        {
                            new ConfigProperty("targetAuthorId", new ConfigStringNode("row.1"))
                        })
                    }))
                }));

            ConfigNormalizationResult normalized = ConfigSchemaNormalizer.Normalize(source, schema, "client");
            Assert.That(normalized.IsValid, Is.True);

            var diagnostics = new ConfigReferenceValidator(schema).Validate(
                normalized.Document,
                new ConfigValidationContext("client"));

            Assert.That(
                diagnostics.Select(diagnostic => diagnostic.Code),
                Does.Contain("CONFIG_REFERENCE_TARGET_INVALID"));
        }

        private static ConfigDocument Document(string categoryReference)
        {
            return new ConfigDocument(
                "sample.refs",
                "zgs.sample.refs",
                1,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty(
                        "categories",
                        new ConfigArrayNode(new ConfigNode[]
                        {
                            new ConfigObjectNode(new[]
                            {
                                new ConfigProperty("id", new ConfigStringNode("category.a"))
                            })
                        })),
                    new ConfigProperty(
                        "items",
                        new ConfigArrayNode(new ConfigNode[]
                        {
                            new ConfigObjectNode(new[]
                            {
                                new ConfigProperty("id", new ConfigStringNode("item.a")),
                                new ConfigProperty(
                                    "categoryId",
                                    new ConfigStringNode(categoryReference))
                            })
                        }))
                }));
        }

        private static ConfigDocument CompositeDocument(bool includeDuplicateTuple)
        {
            var rows = new System.Collections.Generic.List<ConfigNode>
            {
                CompositeAlias("item", "id", "legacy.a", "item.a"),
                CompositeAlias("item", "id", "legacy.b", "item.b")
            };
            if (includeDuplicateTuple)
            {
                rows.Add(CompositeAlias("item", "id", "legacy.a", "item.replacement"));
            }

            return new ConfigDocument(
                "sample.composite-refs",
                "zgs.sample.composite-refs",
                1,
                new ConfigObjectNode(new[]
                {
                    new ConfigProperty("aliases", new ConfigArrayNode(rows))
                }));
        }

        private static ConfigObjectNode CompositeAlias(
            string domain,
            string kind,
            string legacyId,
            string canonicalId)
        {
            return new ConfigObjectNode(new[]
            {
                new ConfigProperty("domain", new ConfigStringNode(domain)),
                new ConfigProperty("kind", new ConfigStringNode(kind)),
                new ConfigProperty("legacyId", new ConfigStringNode(legacyId)),
                new ConfigProperty("canonicalId", new ConfigStringNode(canonicalId))
            });
        }
    }
}
