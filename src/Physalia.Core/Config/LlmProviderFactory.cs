// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

using Physalia.Core.Models;
using Physalia.Core.Models.Defaults;
using Physalia.Core.Models.Named;
using Physalia.Core.Providers;
using Physalia.Core.Providers.ClaudeCode;
using Physalia.Core.Providers.Codex;
using Physalia.Core.Providers.Named;
using Physalia.Core.Models.Protocol;

namespace Physalia.Core.Config;

/// <summary>
/// Returns the singleton provider instance that corresponds to a given <see cref="ModelConfig"/> type.
/// One <see cref="System.Net.Http.HttpClient"/> is shared across all calls of the same provider type.
/// </summary>
public static class LlmProviderFactory
{
    private static readonly AnthropicProvider _anthropic = new();
    private static readonly OpenAICompatibleProvider _openAICompatible = new();
    private static readonly OpenAIResponsesProvider _openAIResponses = new();
    private static readonly GeminiProvider _gemini = new();
    private static readonly ClaudeCodeProvider _claudeCode = new();
    private static readonly CodexProvider _codex = new();

    /// <summary>
    /// Returns the provider for the given config, or null if the config type is not recognised.
    /// </summary>
    /// <param name="config">The model configuration to resolve a provider for.</param>
    /// <returns>A shared provider instance, or null.</returns>
    public static ILlmProvider? GetProvider(ModelConfig config) => config switch
    {
        AnthropicConfig             => _anthropic,
        GeminiProtocolConfig        => _gemini,
        // The GPT-6 Astra line cannot call tools on Chat Completions; on OpenAI's own endpoint
        // those models go to /responses. The rule lives in the defaults table, not here.
        OpenAICompatibleConfig c when OpenAIModelDefaults.RequiresResponsesApi(c.ModelId, c.BaseUrl)
                                    => _openAIResponses,
        OpenAICompatibleConfig      => _openAICompatible,
        ClaudeCodeConfig            => _claudeCode,
        CodexConfig                 => _codex,
        _                           => null,
    };
}
