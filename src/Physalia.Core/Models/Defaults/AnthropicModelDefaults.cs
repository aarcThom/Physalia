// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Physalia.Core.Models.Defaults;

/// <summary>
/// The living table of known Anthropic model behaviours. The request builder consults
/// this to shape thinking and sampling parameters per model, so models work correctly
/// with nothing wired into a Tweaker; explicit Tweaker values still override.
/// Update the table as Anthropic ships models — this file is the single place that
/// knowledge lives.
/// </summary>
/// <remarks>
/// Design guidelines for editing this table: <c>planning/model-defaults.md</c> (repo root).
/// Source: platform.claude.com/docs/en/build-with-claude/adaptive-thinking and
/// platform.claude.com/docs/en/build-with-claude/effort (checked 2026-07-25; the 5.5 / 5.6 /
/// Haiku 5.5 rows checked 2026-12-30 against the Claude API model-migration guide).
/// Generational summary: Sonnet 4.6 / Opus 4.6 and earlier accept
/// the manual <c>enabled</c>/<c>budget_tokens</c> form and normal sampling parameters.
/// Opus 5 / Sonnet 5 / Opus 4.7+ / Fable / Mythos are adaptive-only (manual form is
/// 400-rejected), reject non-default temperature/top_p/top_k on every request, and default
/// their thinking display to "omitted" (empty thinking deltas) — visible thinking must be
/// requested via <c>display: "summarized"</c>. The 4.6+ generations accept
/// <c>output_config: { effort }</c> (server default "high"); older models 400 on it.
/// Opus 5 additionally thinks by DEFAULT (unlike Opus 4.7/4.8, where omitting the field
/// meant no thinking), so max_tokens must leave room for reasoning plus the answer.
/// Opus 5 caveat not modelled here because the request builder never sends a high effort
/// level: <c>thinking: { type: "disabled" }</c> is accepted only at effort "high" or
/// below, and 400s at "xhigh"/"max". If an effort input is ever exposed, that pairing
/// becomes a new <see cref="Entry"/> axis rather than a special case in the provider.
/// Opus 5.5 / 5.6 and Sonnet 5.5 / 5.6 go further: thinking cannot be disabled at ANY effort,
/// and their effort default is "medium". An explicit "off" on a model that cannot disable
/// thinking is honoured as closely as the API allows: no thinking config, effort "low".
/// </remarks>
public static class AnthropicModelDefaults
{
    /// <summary>
    /// The behavioural profile of an Anthropic model family.
    /// </summary>
    /// <param name="SupportsAdaptive">Whether <c>thinking: { type: "adaptive" }</c> is accepted.</param>
    /// <param name="SupportsManualBudget">Whether <c>thinking: { type: "enabled", budget_tokens }</c> is accepted.</param>
    /// <param name="ThinkingOnByDefault">
    /// Whether the API runs thinking (and bills for it) even when the request carries no
    /// thinking config. When true, the request builder asks for summarized display by
    /// default so the billed thinking is actually visible.
    /// </param>
    /// <param name="SupportsDisabled">Whether <c>thinking: { type: "disabled" }</c> is accepted.</param>
    /// <param name="AllowsSampling">
    /// Whether non-default temperature/top_p/top_k are accepted. The newest generations
    /// reject them on every request, thinking or not.
    /// </param>
    /// <param name="SupportsEffort">
    /// Whether <c>output_config: { effort }</c> is accepted. The request builder sends
    /// effort "medium" alongside adaptive thinking on these models to temper the server
    /// default ("high"), which over-reasons in pipeline loops and starves the answer of
    /// max_tokens budget. Older models 400 on the field, so the fallback omits it.
    /// </param>
    public sealed record Entry(
        bool SupportsAdaptive,
        bool SupportsManualBudget,
        bool ThinkingOnByDefault,
        bool SupportsDisabled,
        bool AllowsSampling,
        bool SupportsEffort);

    /// <summary>
    /// Conservative profile for models not in the table: manual budget form only,
    /// thinking off unless requested, sampling parameters accepted. Matches Sonnet 4.5 /
    /// Opus 4.5 and earlier thinking-capable models.
    /// </summary>
    public static Entry Fallback { get; } = new(
        SupportsAdaptive: false,
        SupportsManualBudget: true,
        ThinkingOnByDefault: false,
        SupportsDisabled: true,
        AllowsSampling: true,
        SupportsEffort: false);

    // Ordered — first substring match wins, so put more specific patterns first.
    // Patterns are matched case-insensitively against the full model ID, which keeps
    // date-suffixed IDs (claude-sonnet-5-20260201) and namespaced IDs working.
    private static readonly (string Pattern, Entry Entry)[] KnownModels =
    {
        // Fable / Mythos: adaptive always on, cannot be disabled, no sampling params.
        ("fable", new Entry(true, false, true, false, false, true)),
        ("mythos-preview", new Entry(true, true, true, false, false, true)),
        ("mythos", new Entry(true, false, true, false, false, true)),

        // Opus 5.5 / 5.6 and Sonnet 5.5 / 5.6: adaptive-only and thinking can NOT be turned
        // off — {type:"disabled"} is a 400 at every effort level (Sonnet 5.5's only off-switch,
        // "between_tools", is not modelled). These must precede "opus-5"/"sonnet-5", which
        // would otherwise match them and send the rejected "disabled" form.
        ("opus-5-6", new Entry(true, false, true, false, false, true)),
        ("opus-5-5", new Entry(true, false, true, false, false, true)),
        ("sonnet-5-6", new Entry(true, false, true, false, false, true)),
        ("sonnet-5-5", new Entry(true, false, true, false, false, true)),

        // Opus 5: adaptive-only, thinking ON by default (the break from 4.7/4.8), no
        // sampling params. "opus-5" cannot collide with "opus-4-5" — the generation digit
        // sits directly after "opus-".
        ("opus-5", new Entry(true, false, true, true, false, true)),

        // Opus 4.7 / 4.8: adaptive-only, thinking off unless requested, no sampling params.
        ("opus-4-8", new Entry(true, false, false, true, false, true)),
        ("opus-4-7", new Entry(true, false, false, true, false, true)),

        // Sonnet 5: adaptive-only, thinking ON by default, no sampling params.
        ("sonnet-5", new Entry(true, false, true, true, false, true)),

        // Haiku 5.5: adaptive, thinking ON by default, budget_tokens removed, non-default
        // sampling rejected. "disabled" is accepted at effort "high" or below — the builder
        // never sends an effort with it, and the model's own default is "medium".
        // (Haiku 4.5 is deliberately absent: it still takes the manual form — the fallback.)
        ("haiku-5", new Entry(true, false, true, true, false, true)),

        // Opus 4.6 / Sonnet 4.6: adaptive and (deprecated) manual both accepted,
        // thinking off by default, sampling params accepted.
        ("opus-4-6", new Entry(true, true, false, true, true, true)),
        ("sonnet-4-6", new Entry(true, true, false, true, true, true)),
    };

    /// <summary>
    /// Resolves the behavioural profile for a model ID, falling back to
    /// <see cref="Fallback"/> for unknown models.
    /// </summary>
    /// <param name="modelId">The Anthropic model identifier.</param>
    /// <returns>The matching profile, or the conservative fallback.</returns>
    public static Entry Resolve(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return Fallback;
        }

        foreach ((string pattern, Entry entry) in KnownModels)
        {
            if (modelId.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return Fallback;
    }
}
