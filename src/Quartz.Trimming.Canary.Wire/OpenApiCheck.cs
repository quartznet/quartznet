#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using static Quartz.Trimming.Canary.Wire.CanarySteps;

namespace Quartz.Trimming.Canary.Wire;

/// <summary>
/// The HTTP API describes itself to an OpenAPI generator with reflection off (#4528): every type its endpoints
/// put in the API descriptions has a JSON schema from the application's HTTP JSON options.
/// </summary>
/// <remarks>
/// What <c>Microsoft.AspNetCore.OpenApi</c> does, without the package: the API explorer describes the
/// endpoints, and <see cref="JsonSchemaExporter" /> exports a schema over the options for each request body,
/// route and query parameter, response and <c>[Consumes]</c> type. A type with no generated metadata throws, as
/// <c>OpenApi.Calendar</c> did when the document was generated.
/// </remarks>
internal static class OpenApiCheck
{
    private const string ApiPrefix = "quartz-api/";

    /// <summary>
    /// The route that reads one calendar. Its response is the calendar's shadow type, which the canary cannot
    /// name: it is internal to <c>Quartz.AspNetCore</c>.
    /// </summary>
    private const string CalendarRoute = ApiPrefix + "schedulers/{schedulerName}/calendars/{calendarName}";

    /// <summary>
    /// The calendar's properties, as the options' camelCase policy names them.
    /// </summary>
    private static readonly string[] CalendarProperties =
    [
        "type", "description", "timeZoneId", "baseCalendar", "excludedDays",
        "cronExpressionString", "rangeStart", "rangeEnd", "invertTimeRange", "excludedDates",
    ];

    public static Task<bool> Run(IServiceProvider host)
    {
        (string Name, Func<Task<string>> Step)[] steps =
        [
            ("schemas", () => Task.FromResult(Schemas(host))),
            ("calendar-schema", () => Task.FromResult(CalendarSchema(host))),
        ];

        return CanarySteps.Run("openapi", steps);
    }

    private static string Schemas(IServiceProvider host)
    {
        JsonSerializerOptions options = SerializerOptions(host);
        List<ApiDescription> descriptions = Descriptions(host);
        Expect(descriptions.Count > 0, "the API explorer describes none of the HTTP API's endpoints.");

        List<Type> types = DescribedTypes(descriptions);
        List<string> missing = [];
        foreach (Type type in types)
        {
            try
            {
                JsonSchemaExporter.GetJsonSchemaAsNode(options, type);
            }
            catch (NotSupportedException)
            {
                missing.Add(Name(type));
            }
        }

        Expect(missing.Count == 0,
            $"{missing.Count} of the {types.Count} types the endpoints describe have no JSON metadata, so generating an OpenAPI document throws at the first: {string.Join(", ", missing)}");

        return $"{descriptions.Count} operations describe {types.Count} types, and each has a JSON schema";
    }

    private static string CalendarSchema(IServiceProvider host)
    {
        ApiDescription calendar = Descriptions(host).SingleOrDefault(static description => description.HttpMethod == "GET" && description.RelativePath == CalendarRoute)
            ?? throw new CanaryFailedException($"the API explorer does not describe GET {CalendarRoute}.");

        Type? calendarType = calendar.SupportedResponseTypes.SingleOrDefault(static response => response.StatusCode == 200)?.Type;
        Expect(calendarType is not null, $"GET {CalendarRoute} describes no 200 response type.");

        JsonNode schema = JsonSchemaExporter.GetJsonSchemaAsNode(SerializerOptions(host), calendarType);
        string[] names = schema["properties"] is JsonObject properties ? [.. properties.Select(static property => property.Key)] : [];

        Expect(names.Order(StringComparer.Ordinal).SequenceEqual(CalendarProperties.Order(StringComparer.Ordinal)),
            $"{calendarType.Name}'s schema names the properties [{string.Join(", ", names)}], not [{string.Join(", ", CalendarProperties)}].");

        return $"{calendarType.Name}'s schema names its {names.Length} properties as the payload does, {names[0]} to {names[^1]}";
    }

    private static JsonSerializerOptions SerializerOptions(IServiceProvider host)
    {
        return host.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
    }

    private static List<ApiDescription> Descriptions(IServiceProvider host)
    {
        return host.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(static group => group.Items)
            .Where(static description => description.RelativePath?.StartsWith(ApiPrefix, StringComparison.Ordinal) == true)
            .ToList();
    }

    /// <summary>
    /// The types the OpenAPI package asks a schema for: each JSON request body, each route, query and header
    /// parameter, and each response that has content. Also each request type an endpoint's <c>[Consumes]</c> or
    /// <c>Accepts</c> names, all of them, which the API explorer passes over when the handler binds a body of its own.
    /// </summary>
    private static List<Type> DescribedTypes(List<ApiDescription> descriptions)
    {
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

            foreach (IAcceptsMetadata accepts in description.ActionDescriptor.EndpointMetadata.OfType<IAcceptsMetadata>())
            {
                if (accepts.RequestType is { } requestType)
                {
                    types.Add(requestType);
                }
            }
        }

        return [.. types];
    }

    private static string Name(Type type)
    {
        return Nullable.GetUnderlyingType(type) is { } underlying ? Name(underlying) + "?" : type.FullName ?? type.Name;
    }
}
