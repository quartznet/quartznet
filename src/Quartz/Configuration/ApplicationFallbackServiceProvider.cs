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

using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Configuration;

/// <summary>
/// Answers from a container Quartz built beside the application's, and then from the application's.
/// </summary>
/// <remarks>
/// <para>
/// A runtime tenant, a dashboard window and an attached store's probe each live in a container of their
/// own, holding their scheduler's registrations and the shared services forwarded to it, and none of the
/// application's own. Where a store's connections come from is the application's to say: the
/// <c>DbDataSource</c> a recipe names by key or asks for unkeyed, and the configuration a connection
/// string is named in, are registered there. The same recipe given to <c>AddQuartz</c> finds them; this is
/// what lets one replayed in a container of its own find them too (#4518).
/// </para>
/// <para>
/// The container's own answer comes first, so a data source the recipe registered itself is still the one
/// it gets. What comes from the application stays the application's: the container that asked did not
/// create it, and a container disposes only what it created.
/// </para>
/// <para>
/// Options are the exception, decided by <see cref="ApplicationLink.Options" /> exactly as a runtime
/// scheduler's components have them decided: a container answers for an options type nobody configured
/// with a defaulted instance, so a factory reading the application's settings would otherwise read
/// none of them.
/// </para>
/// <para>
/// Only single services are passed on. A container answers an enumerable with an empty sequence rather
/// than with nothing, so <c>GetServices</c> answers from the container alone.
/// </para>
/// </remarks>
internal sealed class ApplicationFallbackServiceProvider : IKeyedServiceProvider
{
    private readonly IServiceProvider own;
    private readonly ApplicationLink link;

    private ApplicationFallbackServiceProvider(IServiceProvider own, ApplicationLink link)
    {
        this.own = own;
        this.link = link;
    }

    /// <summary>
    /// <paramref name="provider" /> itself in the application's container, and <paramref name="provider" />
    /// then the application's in a container that was built beside it.
    /// </summary>
    /// <remarks>
    /// A container built beside the application says so with an <see cref="ApplicationLink" />, which is
    /// what <c>SchedulerGeneration</c> registers for every runtime scheduler and an attached store registers
    /// for its probe. The application's own container has none, so nothing about it changes.
    /// </remarks>
    public static IServiceProvider For(IServiceProvider provider)
    {
        return provider.GetService<ApplicationLink>() is { } link
            ? new ApplicationFallbackServiceProvider(provider, link)
            : provider;
    }

    public object? GetService(Type serviceType)
    {
        if (serviceType.IsConstructedGenericType && ApplicationLink.IsOptionsService(serviceType.GetGenericTypeDefinition()))
        {
            return link.Options(own, serviceType);
        }

        return own.GetService(serviceType) ?? link.Application.GetService(serviceType);
    }

    public object? GetKeyedService(Type serviceType, object? serviceKey)
    {
        return Keyed(own, serviceType, serviceKey) ?? Keyed(link.Application, serviceType, serviceKey);
    }

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
    {
        return GetKeyedService(serviceType, serviceKey)
            ?? throw new InvalidOperationException(
                $"No service for type '{serviceType}' with key '{serviceKey}' has been registered, either in the "
                + "scheduler's own container or in the application's.");
    }

    private static object? Keyed(IServiceProvider provider, Type serviceType, object? serviceKey)
    {
        return (provider as IKeyedServiceProvider)?.GetKeyedService(serviceType, serviceKey);
    }
}
