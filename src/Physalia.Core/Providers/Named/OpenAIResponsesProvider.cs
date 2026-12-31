// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

using Physalia.Core.Providers.OpenAiResponses;

namespace Physalia.Core.Providers.Named;

/// <summary>
/// Provider for OpenAI's Responses endpoint. Takes the same
/// <see cref="Physalia.Core.Models.Named.OpenAICompatibleConfig"/> as
/// <see cref="OpenAICompatibleProvider"/>; <see cref="Physalia.Core.Config.LlmProviderFactory"/>
/// picks this one only for the models that cannot call tools on Chat Completions.
/// </summary>
public sealed class OpenAIResponsesProvider : OpenAIResponsesProtocolProvider
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OpenAIResponsesProvider"/> class.
    /// </summary>
    public OpenAIResponsesProvider()
    {
    }
}
