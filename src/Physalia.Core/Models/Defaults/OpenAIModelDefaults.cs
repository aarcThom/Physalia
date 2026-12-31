// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Physalia.Core.Models.Defaults;

/// <summary>
/// The living table of known model behaviours on the OpenAI Chat Completions wire format
/// (OpenAI, DeepSeek, OpenRouter, Groq, llama.cpp). The request builder consults this to
/// shape per-model parameters so models work correctly with nothing wired into a Tweaker;
/// explicit Tweaker values still override. Update the table as providers ship models —
/// this file is the single place that knowledge lives.
/// </summary>
/// <remarks>
/// Design guidelines for editing this table: <c>planning/model-defaults.md</c> (repo root).
/// Sources (checked 2026-07-11): api-docs.deepseek.com/guides/thinking_mode (DeepSeek V4
/// emits reasoning_content only when the body carries <c>thinking: { type: "enabled" }</c>;
/// deepseek-chat/deepseek-reasoner retire 2026-07-24) and the OpenAI reasoning-model docs
/// (o-series / GPT-5 require <c>max_completion_tokens</c> instead of <c>max_tokens</c> and
/// reject sampling parameters). GPT-6 / GPT-5.6 tool rules checked 2026-12-30 against
/// learn.microsoft.com/azure/foundry/openai/how-to/reasoning ("Tool calling with reasoning
/// models"), which mirrors OpenAI's Chat Completions behaviour: function tools on
/// /v1/chat/completions are limited by reasoning effort, and the Astra line plus
/// gpt-6.1-sol / gpt-6.2-sol accept function tools ONLY on /v1/responses.
/// </remarks>
public static class OpenAIModelDefaults
{
    /// <summary>
    /// The behavioural profile of a model family on the OpenAI protocol.
    /// </summary>
    /// <param name="ThinkingOnByDefault">
    /// Whether to send <c>thinking: { type: "enabled" }</c> when the config does not say
    /// otherwise — the opt-in DeepSeek V4 requires before it emits reasoning.
    /// </param>
    /// <param name="UsesMaxCompletionTokens">
    /// Whether the model requires <c>max_completion_tokens</c> instead of the deprecated
    /// <c>max_tokens</c> (OpenAI reasoning models reject the latter).
    /// </param>
    /// <param name="AllowsSampling">
    /// Whether temperature/top_p are accepted. OpenAI reasoning models reject them.
    /// </param>
    /// <param name="Tools">
    /// How the model accepts function tools on Chat Completions. See <see cref="ChatTools"/>.
    /// </param>
    public sealed record Entry(
        bool ThinkingOnByDefault,
        bool UsesMaxCompletionTokens,
        bool AllowsSampling,
        ChatTools Tools = ChatTools.Any);

    /// <summary>
    /// How a model accepts function tools on the Chat Completions endpoint. GPT-5.6 and GPT-6
    /// tie this to <c>reasoning_effort</c>, and sending <c>tools</c> alone is enough to trigger
    /// the 400 on the models whose default effort is not <c>none</c>.
    /// </summary>
    public enum ChatTools
    {
        /// <summary>Tools work at any reasoning effort.</summary>
        Any,

        /// <summary>
        /// Tools work only with <c>reasoning_effort</c> omitted (or <c>none</c>); any explicit
        /// effort is rejected alongside tools. GPT-5.6 — omitted, the model still reasons.
        /// </summary>
        OmitEffort,

        /// <summary>
        /// Tools work only with <c>reasoning_effort: "none"</c> — the model calls tools without
        /// reasoning. gpt-6-sol, gpt-6-luna, gpt-6.1-terra.
        /// </summary>
        EffortNone,

        /// <summary>
        /// Function tools are rejected on Chat Completions outright; they need the Responses API.
        /// gpt-6-astra, gpt-6.1-sol, gpt-6.2-astra, gpt-6.2-sol, gpt-6.3-astra.
        /// </summary>
        ResponsesOnly,
    }

    /// <summary>
    /// Profile for models not in the table: plain chat-completions behaviour.
    /// </summary>
    public static Entry Fallback { get; } = new(
        ThinkingOnByDefault: false,
        UsesMaxCompletionTokens: false,
        AllowsSampling: true);

    private static readonly Entry OpenAIReasoning = new(false, true, false);
    private static readonly Entry DeepSeekThinking = new(true, false, true);
    private static readonly Entry Gpt56 = OpenAIReasoning with { Tools = ChatTools.OmitEffort };
    private static readonly Entry Gpt6ToolsWithoutReasoning = OpenAIReasoning with { Tools = ChatTools.EffortNone };
    private static readonly Entry Gpt6ResponsesOnlyTools = OpenAIReasoning with { Tools = ChatTools.ResponsesOnly };

    // Matched with Contains against the model ID with any "provider/" namespace stripped.
    // Ordered — first match wins.
    private static readonly (string Pattern, Entry Entry)[] ContainsModels =
    {
        // DeepSeek V4: thinking must be requested explicitly to see reasoning_content.
        // (deepseek-reasoner thinks without the field, so it is intentionally absent here.)
        ("deepseek-v4", DeepSeekThinking),
    };

    // Matched with StartsWith against the namespace-stripped, lowercased model ID —
    // "o1"/"o3"/"o4" as Contains patterns would false-match unrelated names.
    private static readonly (string Prefix, Entry Entry)[] PrefixModels =
    {
        // GPT-6: reasoning models (max_completion_tokens, no sampling). The tool rule splits
        // the family, so the specific ids come before the catch-all "gpt-6".
        ("gpt-6-sol", Gpt6ToolsWithoutReasoning),
        ("gpt-6-luna", Gpt6ToolsWithoutReasoning),
        ("gpt-6.1-terra", Gpt6ToolsWithoutReasoning),
        ("gpt-6", Gpt6ResponsesOnlyTools),
        ("gpt-5.6", Gpt56),
        ("gpt-5", OpenAIReasoning),
        ("o1", OpenAIReasoning),
        ("o3", OpenAIReasoning),
        ("o4", OpenAIReasoning),
    };

    /// <summary>
    /// Whether a model on an endpoint must be driven through OpenAI's Responses API instead of
    /// Chat Completions: true for models whose function tools are <see cref="ChatTools.ResponsesOnly"/>,
    /// and only on OpenAI's own endpoint — OpenRouter, Azure and local servers keep their Chat
    /// Completions surface (Azure's Responses path differs from OpenAI's).
    /// </summary>
    /// <param name="modelId">The model identifier.</param>
    /// <param name="baseUrl">The endpoint's base URL.</param>
    /// <returns>true when the request must go to <c>/responses</c>.</returns>
    public static bool RequiresResponsesApi(string? modelId, string? baseUrl)
    {
        if (Resolve(modelId).Tools != ChatTools.ResponsesOnly
            || !Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the behavioural profile for a model ID, falling back to
    /// <see cref="Fallback"/> for unknown models. OpenRouter-style namespaces
    /// ("openai/o3-mini") are stripped before matching.
    /// </summary>
    /// <param name="modelId">The model identifier.</param>
    /// <returns>The matching profile, or the fallback.</returns>
    public static Entry Resolve(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return Fallback;
        }

        int slash = modelId.LastIndexOf('/');
        string normalized = (slash >= 0 ? modelId[(slash + 1) ..] : modelId).Trim();

        foreach ((string pattern, Entry entry) in ContainsModels)
        {
            if (normalized.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        foreach ((string prefix, Entry entry) in PrefixModels)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return Fallback;
    }
}
