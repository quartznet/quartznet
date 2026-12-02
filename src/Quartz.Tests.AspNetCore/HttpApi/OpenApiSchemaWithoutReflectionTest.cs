using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Quartz.AspNetCore;
using Quartz.AspNetCore.HttpApi;

using OpenApiCalendar = Quartz.AspNetCore.HttpApi.OpenApi.Calendar;
using OpenApiTrigger = Quartz.AspNetCore.HttpApi.OpenApi.Trigger;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// Every type the HTTP API's endpoints put in the API descriptions has a JSON schema with reflection-based
/// serialization switched off, as it is in a trimmed or native AOT publish (#4528).
/// </summary>
/// <remarks>
/// <para>
/// An OpenAPI generator asks the application's HTTP JSON options for each request body, parameter and
/// response type the API descriptions name: <c>Microsoft.AspNetCore.OpenApi</c> calls
/// <see cref="JsonSchemaExporter.GetJsonSchemaAsNode(JsonSerializerOptions, Type, JsonSchemaExporterOptions?)" />
/// with them. With reflection off those options answer only from generated metadata, and the OpenAPI
/// shadow types in <c>Quartz.AspNetCore.HttpApi.OpenApi</c> had none, so generating the document threw for
/// <c>OpenApi.Calendar</c>. They are internal, so an application could not add the metadata itself.
/// </para>
/// <para>
/// The test strips <see cref="DefaultJsonTypeInfoResolver" /> from the options, which leaves them as a trimmed
/// publish has them, then does what the OpenAPI package does for every description of Quartz's endpoints.
/// <c>Quartz.Trimming.Canary.Wire</c> does the same under real reflection-off.
/// </para>
/// </remarks>
public sealed class OpenApiSchemaWithoutReflectionTest
{
    [Test]
    public async Task EveryDescribedTypeHasASchemaWithReflectionOff()
    {
        await using WebApplication app = await StartApp(reflection: false);
        JsonSerializerOptions options = SerializerOptions(app);

        List<Type> described = DescribedTypes(app);
        described.Should().Contain([typeof(OpenApiCalendar), typeof(OpenApiTrigger)],
            "the enumeration has to reach the shadow types, or it proves nothing about them");

        List<string> missing = [];
        foreach (Type type in described)
        {
            try
            {
                JsonSchemaExporter.GetJsonSchemaAsNode(options, type);
            }
            catch (NotSupportedException)
            {
                missing.Add(TypeName(type));
            }
        }

        // Joined, so that a failure names every type rather than the first.
        string.Join(", ", missing).Should().BeEmpty(
            "an OpenAPI generator exports a schema for every type the endpoints describe, and with reflection off "
            + "a type without generated metadata throws, which fails the whole document");
    }

    /// <summary>
    /// The generated metadata says what reflection says: the same properties, under the names the options'
    /// camelCase policy gives them, with the same schema for each.
    /// </summary>
    [TestCase(typeof(OpenApiCalendar))]
    [TestCase(typeof(OpenApiTrigger))]
    public async Task TheSchemaWithReflectionOffIsTheOneReflectionGives(Type shadowType)
    {
        await using WebApplication withReflection = await StartApp(reflection: true);
        await using WebApplication withoutReflection = await StartApp(reflection: false);

        JsonNode reflected = JsonSchemaExporter.GetJsonSchemaAsNode(SerializerOptions(withReflection), shadowType);
        JsonNode generated = JsonSchemaExporter.GetJsonSchemaAsNode(SerializerOptions(withoutReflection), shadowType);

        SerializerOptions(withoutReflection).GetTypeInfo(shadowType).OriginatingResolver.Should().BeOfType<HttpApiOpenApiJsonContext>(
            "with reflection off, the generated context is what answers for the shadow type");

        string[] generatedNames = PropertyNames(generated);
        generatedNames.Should().Equal(PropertyNames(reflected),
            "the shadow type documents the payload, so metadata the compiler wrote must name the same properties reflection does");
        generatedNames.Should().Contain(shadowType == typeof(OpenApiCalendar) ? "baseCalendar" : "startTimeUtc",
            "the names come from the options' camelCase policy, not from the CLR names");

        generated.ToJsonString().Should().Be(reflected.ToJsonString(),
            "nothing about a property, its type or its nullability may be lost when the metadata is generated");
    }

    /// <summary>
    /// The generated metadata stands behind reflection, so an application with reflection on is answered
    /// exactly as before.
    /// </summary>
    [Test]
    public async Task WithReflectionOnTheShadowTypesAreStillAnsweredByReflection()
    {
        await using WebApplication app = await StartApp(reflection: true);

        JsonTypeInfo typeInfo = SerializerOptions(app).GetTypeInfo(typeof(OpenApiCalendar));

        typeInfo.OriginatingResolver.Should().BeOfType<DefaultJsonTypeInfoResolver>(
            "an application that serializes with reflection must keep the document it always had");
    }

    private static async Task<WebApplication> StartApp(bool reflection)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzHttpApi();
        builder.Services.AddEndpointsApiExplorer();

        if (!reflection)
        {
            // After every Configure, QuartzJsonOptionsSetup's included: what a trimmed publish never has.
            builder.Services.PostConfigure<JsonOptions>(static options =>
            {
                IList<IJsonTypeInfoResolver> chain = options.SerializerOptions.TypeInfoResolverChain;
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    if (chain[i] is DefaultJsonTypeInfoResolver)
                    {
                        chain.RemoveAt(i);
                    }
                }
            });
        }

        WebApplication app = builder.Build();
        app.MapQuartzHttpApi().AllowAnonymous();

        // Started, because the API explorer reads the endpoints the started pipeline registered.
        await app.StartAsync();
        return app;
    }

    private static JsonSerializerOptions SerializerOptions(WebApplication app)
    {
        return app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
    }

    /// <summary>
    /// The types <c>Microsoft.AspNetCore.OpenApi</c> asks a schema for, from the descriptions of the endpoints
    /// Quartz mapped: each JSON request body, each route, query and header parameter, and each response that
    /// has content. Also every request type an endpoint's <c>[Consumes]</c> or <c>Accepts</c> names.
    /// </summary>
    private static List<Type> DescribedTypes(WebApplication app)
    {
        List<ApiDescription> descriptions = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items
            .SelectMany(static group => group.Items)
            .Where(static description => description.ActionDescriptor.EndpointMetadata.OfType<QuartzEndpointMarker>().Any())
            .ToList();

        descriptions.Should().NotBeEmpty("the HTTP API is mapped, so the API explorer describes its endpoints");

        HashSet<Type> types = [];
        foreach (ApiDescription description in descriptions)
        {
            foreach (ApiParameterDescription parameter in description.ParameterDescriptions)
            {
                if (parameter.Source == BindingSource.Body)
                {
                    // A Stream or PipeReader body as well: the package asks the exporter for its schema and rewrites
                    // it as binary only afterwards, so a body type without metadata throws whatever it is.
                    if (parameter.Type is { } bodyType)
                    {
                        types.Add(bodyType);
                    }

                    continue;
                }

                types.Add(parameter.Type ?? typeof(string));

                // The package falls back to the model type for an enum bound as a string and for a type with TryParse.
                if (parameter.ModelMetadata?.ModelType is { } modelType)
                {
                    types.Add(modelType);
                }
            }

            foreach (ApiResponseType response in description.SupportedResponseTypes)
            {
                if (response.Type is { } responseType && response.ApiResponseFormats.Count > 0)
                {
                    types.Add(responseType);
                }
            }

            // What every [Consumes] and Accepts names, not only the last. The API explorer passes over it when the
            // handler binds a body of its own, so the package does not ask for it, but a generator that reads the
            // endpoint's metadata does.
            foreach (IAcceptsMetadata accepts in description.ActionDescriptor.EndpointMetadata.OfType<IAcceptsMetadata>())
            {
                if (accepts.RequestType is { } requestType)
                {
                    types.Add(requestType);
                }
            }
        }

        return [.. types.OrderBy(TypeName, StringComparer.Ordinal)];
    }

    private static string[] PropertyNames(JsonNode schema)
    {
        return [.. schema["properties"]!.AsObject().Select(static property => property.Key)];
    }

    private static string TypeName(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.FullName ?? type.Name;
        }

        string name = type.GetGenericTypeDefinition().FullName!;
        return $"{name[..name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
    }
}
