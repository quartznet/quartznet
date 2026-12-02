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

using System.Text.Json.Serialization;

namespace Quartz.AspNetCore.HttpApi;

/// <summary>
/// The types the HTTP API's endpoints describe themselves with to an OpenAPI generator, as metadata the
/// compiler wrote.
/// </summary>
/// <remarks>
/// <para>
/// An OpenAPI generator asks the application's HTTP JSON options for a schema of every request body,
/// parameter and response type in the endpoints' API descriptions: <c>Microsoft.AspNetCore.OpenApi</c> calls
/// <c>JsonSchemaExporter.GetJsonSchemaAsNode</c> with each. In a trimmed or native AOT publish those options
/// have only generated metadata. The shadow types in <c>Quartz.AspNetCore.HttpApi.OpenApi</c>, which
/// <c>[ProducesResponseType]</c> and <c>[Consumes]</c> name, had none, and neither did the
/// <see cref="TriggerState" /> the trigger listing filters by. Generating the document threw at
/// <c>OpenApi.Calendar</c>, and the types are internal, so an application could not add the metadata itself
/// (#4528). <c>OpenApiSchemaWithoutReflectionTest</c> and <c>Quartz.Trimming.Canary.Wire</c> find a type an
/// endpoint adds without it.
/// </para>
/// <para>
/// <see cref="QuartzJsonOptionsSetup" /> adds this at the end of the chain, behind reflection, as it adds
/// <see cref="HttpApiProblemDetailsJsonContext" />. An application with reflection-based serialization is
/// answered from reflection, as it always was. Nothing here is ever serialized: the endpoints read and write
/// the contract's own types, which <c>HttpApiJsonContext</c> answers. The nullable
/// <see cref="TriggerState" /> is here rather than there because it is a query parameter, never a body.
/// </para>
/// <para>
/// <see cref="JsonSourceGenerationMode.Metadata" />, for the reason <c>HttpApiJsonContext</c> gives: the
/// options in use are never the ones this context was declared with. Their camelCase policy and enum
/// converters name the schema's properties and values, as they do with reflection.
/// </para>
/// </remarks>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(OpenApi.AddCalendarRequest))]
[JsonSerializable(typeof(OpenApi.Calendar))]
[JsonSerializable(typeof(OpenApi.RescheduleJobRequest))]
[JsonSerializable(typeof(OpenApi.ScheduleJobRequest))]
[JsonSerializable(typeof(OpenApi.ScheduleJobsRequest))]
[JsonSerializable(typeof(OpenApi.ScheduleJobsRequestItem))]
[JsonSerializable(typeof(OpenApi.TimeOfDay))]
[JsonSerializable(typeof(OpenApi.Trigger))]
[JsonSerializable(typeof(OpenApi.Trigger[]))]
[JsonSerializable(typeof(OpenApi.UpdateTriggerDetailsRequest))]
[JsonSerializable(typeof(TriggerState?))]
internal sealed partial class HttpApiOpenApiJsonContext : JsonSerializerContext;
