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

namespace Quartz.HttpApiContract;

/// <summary>
/// A read the HTTP client refused before sending it, because the host runs a Quartz too old to answer it: one that
/// would ignore a filter and answer with rows the filter excludes.
/// </summary>
/// <remarks>
/// A <see cref="NotSupportedException" />, as every read a target cannot answer is, so a caller that catches that
/// still does. The dashboard tells it apart from a store that keeps no history, and reads a trigger without its
/// backfills only when the host is too old for them.
/// </remarks>
internal sealed class OlderHostException : NotSupportedException
{
    public OlderHostException(string message, Version? hostVersion, Version required) : base(message)
    {
        HostVersion = hostVersion;
        Required = required;
    }

    /// <summary>
    /// The version the host reported, or <see langword="null" /> when it reported none this client can read.
    /// </summary>
    public Version? HostVersion { get; }

    /// <summary>
    /// The first version that answers the read.
    /// </summary>
    public Version Required { get; }
}
