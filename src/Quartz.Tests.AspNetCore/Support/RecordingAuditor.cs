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

namespace Quartz.Tests.AspNetCore.Support;

/// <summary>
/// An <see cref="IOperatorActionAuditor" /> that keeps every question it is asked and every outcome it is told, and
/// answers as a test says: allow by default, refuse, name a requester, or throw.
/// </summary>
internal sealed class RecordingAuditor : IOperatorActionAuditor
{
    private readonly Lock gate = new();
    private readonly List<OperatorAction> asked = [];
    private readonly List<(OperatorAction Action, OperatorActionOutcome Outcome)> recorded = [];

    /// <summary>The answer to each question; allow by default.</summary>
    public Func<OperatorAction, OperatorActionDecision> Decide { get; set; } = static _ => OperatorActionDecision.Allow();

    /// <summary>What <see cref="Authorize" /> throws instead of answering, or <see langword="null" />.</summary>
    public Exception? AuthorizeThrows { get; set; }

    /// <summary>What <see cref="Record" /> throws after keeping the outcome, or <see langword="null" />.</summary>
    public Exception? RecordThrows { get; set; }

    /// <summary>Whether a token <see cref="Record" /> was handed could be cancelled by the caller.</summary>
    public List<CancellationToken> RecordTokens { get; } = [];

    public List<OperatorAction> Asked
    {
        get
        {
            lock (gate)
            {
                return [.. asked];
            }
        }
    }

    public List<(OperatorAction Action, OperatorActionOutcome Outcome)> Recorded
    {
        get
        {
            lock (gate)
            {
                return [.. recorded];
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            asked.Clear();
            recorded.Clear();
            RecordTokens.Clear();
        }
    }

    public ValueTask<OperatorActionDecision> Authorize(OperatorAction action, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            asked.Add(action);
        }

        if (AuthorizeThrows is { } exception)
        {
            throw exception;
        }

        return new ValueTask<OperatorActionDecision>(Decide(action));
    }

    public ValueTask Record(OperatorAction action, OperatorActionOutcome outcome, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            recorded.Add((action, outcome));
            RecordTokens.Add(cancellationToken);
        }

        if (RecordThrows is { } exception)
        {
            throw exception;
        }

        return ValueTask.CompletedTask;
    }
}
