// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Physalia.Core.Common;
using Physalia.Core.ConvoInstruct;
using Physalia.Core.Models.Protocol;

namespace Physalia.Core.Providers.OpenAiResponses;

/// <summary>
/// Abstract base class for providers that speak OpenAI's Responses wire format
/// (<c>POST /responses</c>). Handles HTTP transport, SSE parsing and input-item serialisation.
/// </summary>
/// <remarks>
/// <para>This exists because the GPT-6 Astra line (and gpt-6.1-sol / gpt-6.2-sol) reject function
/// tools on Chat Completions outright — the Responses API is the only endpoint on which they can
/// drive a Router. Which models are routed here is decided in
/// <see cref="Physalia.Core.Models.Defaults.OpenAIModelDefaults.RequiresResponsesApi"/>; every
/// other OpenAI-compatible model stays on the Chat Completions provider.</para>
///
/// <para>Requests are STATELESS (<c>store: false</c>, the whole history resent each call), which
/// is how every other Physalia provider works and what the Conversation Log assumes. One
/// consequence: OpenAI recommends replaying the model's reasoning items alongside tool results so
/// it can continue its line of thought. Physalia's conversation has no carrier for an opaque
/// reasoning item (thinking is display-only here, exactly as on the Anthropic path), so the model
/// re-reasons after each tool round instead — more tokens, same correctness.</para>
/// </remarks>
public abstract class OpenAIResponsesProtocolProvider : ProtocolProviderBase<OpenAIProtocolConfig>
{
    /// <summary>
    /// Builds the JSON request body. Override in subclasses to add or strip fields.
    /// </summary>
    /// <param name="conversation">The conversation history.</param>
    /// <param name="systemPrompt">The system prompt, sent as <c>instructions</c>.</param>
    /// <param name="config">The provider configuration.</param>
    /// <param name="tools">Tool definitions to advertise to the model, or null/empty to send none.</param>
    /// <returns>A <see cref="JsonObject"/> ready for serialisation.</returns>
    protected virtual JsonObject BuildRequestBody(
        Conversation conversation,
        SystemPrompt systemPrompt,
        OpenAIProtocolConfig config,
        IReadOnlyList<LlmToolDefinition>? tools)
    {
        var body = new JsonObject
        {
            ["model"] = config.ModelId,
            ["stream"] = true,
            ["store"] = false,
            ["input"] = BuildInputArray(conversation),
        };

        if (!systemPrompt.IsEmpty)
        {
            body["instructions"] = systemPrompt.Text;
        }

        // max_output_tokens covers reasoning AND visible output on this endpoint.
        if (config.MaxTokens > 0)
        {
            body["max_output_tokens"] = config.MaxTokens;
        }

        // Only reasoning models are routed here, so no sampling parameters are sent. "auto" asks
        // for the most detailed reasoning summary the model offers, which is what makes thinking
        // visible — the same intent as the Anthropic path's summarized display.
        var reasoning = new JsonObject { ["summary"] = "auto" };
        if (!string.IsNullOrWhiteSpace(config.ReasoningEffort))
        {
            reasoning["effort"] = config.ReasoningEffort;
        }

        body["reasoning"] = reasoning;

        if (tools is { Count: > 0 })
        {
            body["tools"] = BuildToolsArray(tools);
        }

        return body;
    }

    /// <inheritdoc/>
    protected override async Task<Result<IReadOnlyList<string>, LlmError>> FetchAvailableModelsAsync(
        OpenAIProtocolConfig config,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{config.BaseUrl}/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

        var bodyResult = await SendForStringAsync(request, ct);
        if (bodyResult.IsErr(out var bodyErr, out var json))
        {
            return new Result<IReadOnlyList<string>, LlmError>.Err(bodyErr);
        }

        return new Result<IReadOnlyList<string>, LlmError>.Ok(ParseModelIdsFromDataArray(json));
    }

    /// <inheritdoc/>
    protected override async Task<Result<HttpResponseMessage, LlmError>> SendHttpRequestAsync(
        Conversation conversation,
        SystemPrompt systemPrompt,
        OpenAIProtocolConfig config,
        IReadOnlyList<LlmToolDefinition>? tools,
        CancellationToken ct)
    {
        var body = BuildRequestBody(conversation, systemPrompt, config, tools);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/responses");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        return await SendStreamingRequestAsync(request, ct);
    }

    /// <summary>
    /// Parses the Responses SSE stream. Events are identified by the <c>type</c> field of each
    /// <c>data:</c> payload; <c>event:</c> lines are redundant and ignored, and a <c>[DONE]</c>
    /// sentinel is tolerated though the endpoint ends on <c>response.completed</c>.
    /// </summary>
    /// <inheritdoc/>
    protected override async IAsyncEnumerable<Result<LlmResponseChunk, LlmError>> ParseSseStreamAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(stream);

        // Function calls keyed by output_index: the call arrives as output_item.added, its
        // arguments stream as deltas, and output_item.done carries the authoritative final item.
        var calls = new SortedDictionary<int, (string CallId, string Name, StringBuilder Arguments)>();

        // Reasoning summaries are re-emitted inline as <think>…</think>, the convention every
        // provider follows. Separate summary parts are joined with a blank line.
        bool thinkingOpen = false;
        bool needsPartBreak = false;
        bool refused = false;
        bool done = false;

        while (!ct.IsCancellationRequested && !done)
        {
            (string? line, LlmError? readError) = await ReadStreamLineAsync(reader);

            if (readError != null)
            {
                yield return new Result<LlmResponseChunk, LlmError>.Err(readError);
                yield break;
            }

            if (line == null) break;
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;

            string data = line.Substring(6);
            if (data == "[DONE]") break;

            Result<LlmResponseChunk, LlmError>? chunk = null;
            Exception? parseError = null;

            try
            {
                using var doc = JsonDocument.Parse(data);
                JsonElement root = doc.RootElement;
                string type = GetString(root, "type");

                switch (type)
                {
                    case "response.output_text.delta":
                    {
                        string text = GetString(root, "delta");
                        if (text.Length > 0)
                        {
                            string prefix = thinkingOpen ? ThinkingTags.CloseAndSeparate : string.Empty;
                            thinkingOpen = false;
                            chunk = Ok(new LlmResponseChunk(prefix + text, false, null));
                        }

                        break;
                    }

                    case "response.refusal.delta":
                    {
                        // A refusal streams as its own content part. Show it, and report the
                        // stop as a refusal so LLM Call does not pass it on as an answer.
                        refused = true;
                        string text = GetString(root, "delta");
                        if (text.Length > 0)
                        {
                            string prefix = thinkingOpen ? ThinkingTags.CloseAndSeparate : string.Empty;
                            thinkingOpen = false;
                            chunk = Ok(new LlmResponseChunk(prefix + text, false, null));
                        }

                        break;
                    }

                    case "response.reasoning_summary_part.added":
                        if (thinkingOpen)
                        {
                            needsPartBreak = true;
                        }

                        break;

                    case "response.reasoning_summary_text.delta":
                    {
                        string text = GetString(root, "delta");
                        if (text.Length > 0)
                        {
                            string prefix = thinkingOpen
                                ? (needsPartBreak ? "\n\n" : string.Empty)
                                : ThinkingTags.Open;
                            thinkingOpen = true;
                            needsPartBreak = false;
                            chunk = Ok(new LlmResponseChunk(prefix + text, false, null));
                        }

                        break;
                    }

                    case "response.output_item.added":
                    case "response.output_item.done":
                        if (root.TryGetProperty("item", out JsonElement item)
                            && GetString(item, "type") == "function_call")
                        {
                            int index = root.TryGetProperty("output_index", out JsonElement oi) && oi.ValueKind == JsonValueKind.Number
                                ? oi.GetInt32()
                                : calls.Count;
                            string callId = GetString(item, "call_id");
                            string name = GetString(item, "name");
                            string args = GetString(item, "arguments");

                            if (!calls.TryGetValue(index, out var existing))
                            {
                                existing = (callId, name, new StringBuilder());
                                calls[index] = existing;
                            }

                            if (type == "response.output_item.done")
                            {
                                // The finished item is authoritative — replace whatever the
                                // deltas accumulated, and fill any id the added event lacked.
                                existing.Arguments.Clear().Append(args);
                                calls[index] = (
                                    callId.Length > 0 ? callId : existing.CallId,
                                    name.Length > 0 ? name : existing.Name,
                                    existing.Arguments);
                            }
                        }

                        break;

                    case "response.function_call_arguments.delta":
                        if (root.TryGetProperty("output_index", out JsonElement di)
                            && di.ValueKind == JsonValueKind.Number
                            && calls.TryGetValue(di.GetInt32(), out var pending))
                        {
                            pending.Arguments.Append(GetString(root, "delta"));
                        }

                        break;

                    case "response.completed":
                    case "response.incomplete":
                    {
                        root.TryGetProperty("response", out JsonElement response);
                        string stopReason = StopReasonFor(type, response, refused, calls.Count > 0);

                        IReadOnlyList<LlmToolCall>? toolCalls = null;
                        if (calls.Count > 0)
                        {
                            var list = new List<LlmToolCall>(calls.Count);
                            foreach ((string callId, string name, StringBuilder args) in calls.Values)
                            {
                                list.Add(new LlmToolCall(callId, name, args.ToString()));
                            }

                            toolCalls = list;
                        }

                        string? finalDelta = thinkingOpen ? ThinkingTags.Close : null;
                        thinkingOpen = false;

                        chunk = Ok(new LlmResponseChunk(finalDelta, true, ReadUsage(response), toolCalls, stopReason));
                        done = true;
                        break;
                    }

                    case "response.failed":
                    {
                        root.TryGetProperty("response", out JsonElement response);
                        JsonElement error = response.ValueKind == JsonValueKind.Object
                            && response.TryGetProperty("error", out JsonElement e)
                            ? e
                            : default;
                        chunk = new Result<LlmResponseChunk, LlmError>.Err(ErrorFrom(error, "The response failed."));
                        done = true;
                        break;
                    }

                    case "error":
                    {
                        // The fields sit on the event itself; tolerate a nested "error" object too.
                        JsonElement error = root.TryGetProperty("error", out JsonElement nested)
                            && nested.ValueKind == JsonValueKind.Object
                            ? nested
                            : root;
                        chunk = new Result<LlmResponseChunk, LlmError>.Err(
                            ErrorFrom(error, "The provider reported an error mid-stream."));
                        done = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                parseError = ex;
            }

            if (parseError != null)
            {
                yield return new Result<LlmResponseChunk, LlmError>.Err(
                    new LlmError(LlmErrorKind.InvalidRequest, $"Failed to parse event: {parseError.Message}"));
                yield break;
            }

            if (chunk is not null)
            {
                yield return chunk;
            }
        }

        if (ct.IsCancellationRequested)
        {
            yield return new Result<LlmResponseChunk, LlmError>.Err(
                new LlmError(LlmErrorKind.Cancelled, "Stream was cancelled."));
        }
        else if (!done)
        {
            // The stream ended without a terminal event: whatever streamed is partial, and must
            // not be read downstream as a complete answer.
            yield return new Result<LlmResponseChunk, LlmError>.Err(
                new LlmError(LlmErrorKind.Network, "The response stream ended before the response completed."));
        }
    }

    /// <summary>
    /// Maps a terminal event onto the stop-reason vocabulary the rest of Physalia already reads
    /// (<see cref="StopReasons"/>): <c>length</c> for a token-limit cut, <c>content_filter</c> /
    /// <c>refusal</c> for a declined response, <c>tool_calls</c> or <c>stop</c> otherwise.
    /// </summary>
    /// <param name="type">The terminal event type.</param>
    /// <param name="response">The response object carried by the event.</param>
    /// <param name="refused">Whether a refusal content part streamed.</param>
    /// <param name="hasToolCalls">Whether the model called any function.</param>
    /// <returns>The stop reason.</returns>
    private static string StopReasonFor(string type, JsonElement response, bool refused, bool hasToolCalls)
    {
        if (type == "response.incomplete")
        {
            string reason = response.ValueKind == JsonValueKind.Object
                && response.TryGetProperty("incomplete_details", out JsonElement details)
                && details.ValueKind == JsonValueKind.Object
                ? GetString(details, "reason")
                : string.Empty;

            return reason switch
            {
                "max_output_tokens" => "length",
                "content_filter" => "content_filter",
                "" => "incomplete",
                _ => reason,
            };
        }

        if (refused)
        {
            return "refusal";
        }

        return hasToolCalls ? "tool_calls" : "stop";
    }

    /// <summary>
    /// Reads <c>usage</c> from a terminal response object, or null when it carries none.
    /// </summary>
    /// <param name="response">The response object.</param>
    /// <returns>The usage, or null.</returns>
    private static LlmUsage? ReadUsage(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("usage", out JsonElement usage)
            || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int input = GetInt(usage, "input_tokens");
        int output = GetInt(usage, "output_tokens");
        int cached = 0;
        int cacheWrite = 0;
        if (usage.TryGetProperty("input_tokens_details", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
        {
            cached = GetInt(details, "cached_tokens");
            cacheWrite = GetInt(details, "cache_write_tokens");
        }

        // OpenAI's input_tokens INCLUDES the cached part; Physalia's InputTokens is the uncached
        // remainder (the Anthropic convention the run records and Budget Guard were built on).
        return new LlmUsage(Math.Max(0, input - cached - cacheWrite), output)
        {
            CacheReadTokens = cached,
            CacheWriteTokens = cacheWrite,
        };
    }

    private static LlmError ErrorFrom(JsonElement error, string fallback)
    {
        if (error.ValueKind != JsonValueKind.Object)
        {
            return new LlmError(LlmErrorKind.InvalidRequest, fallback);
        }

        string code = GetString(error, "code");
        if (code.Length == 0)
        {
            code = GetString(error, "type");
        }

        string message = GetString(error, "message");
        if (message.Length == 0)
        {
            message = fallback;
        }

        return new LlmError(HttpErrorMapper.MapErrorType(code), code.Length == 0 ? message : $"{code} — {message}");
    }

    private static string GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int GetInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : 0;

    private static Result<LlmResponseChunk, LlmError> Ok(LlmResponseChunk chunk) =>
        new Result<LlmResponseChunk, LlmError>.Ok(chunk);

    /// <summary>
    /// Serialises tool definitions into the Responses <c>tools</c> array — the FLAT function shape
    /// (<c>{ type, name, description, parameters, strict }</c>), not Chat Completions' nested one.
    /// </summary>
    /// <param name="tools">The tool definitions to serialise.</param>
    /// <returns>A JSON array for the request body's <c>tools</c> field.</returns>
    private static JsonArray BuildToolsArray(IReadOnlyList<LlmToolDefinition> tools)
    {
        var array = new JsonArray();
        foreach (LlmToolDefinition tool in tools)
        {
            array.Add(new JsonObject
            {
                ["type"] = "function",
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["parameters"] = ParseToolSchema(tool.InputSchemaJson),

                // Omitted, the endpoint TRIES strict validation when a schema is compatible. Tool
                // schemas here are written for every provider, not for strict mode, so say so.
                ["strict"] = false,
            });
        }

        return array;
    }

    /// <summary>
    /// Serialises the conversation into Responses input items: messages for text and images,
    /// <c>function_call</c> items for an assistant's tool calls and <c>function_call_output</c>
    /// items for their results, in conversation order.
    /// </summary>
    /// <param name="conversation">The conversation history.</param>
    /// <returns>The <c>input</c> array.</returns>
    private static JsonArray BuildInputArray(Conversation conversation)
    {
        var input = new JsonArray();

        foreach (ConversationMessage inbound in conversation.Messages)
        {
            if (inbound.Role == Role.Assistant)
            {
                // Thinking is display-only — assistant history is resent without <think> blocks.
                ConversationMessage message = ThinkingTags.StripAssistantMessage(inbound);

                var text = new StringBuilder();
                var calls = new List<ToolCallContent>();
                foreach (MessageContent block in message.Content)
                {
                    switch (block)
                    {
                        case TextContent t:
                            if (text.Length > 0)
                            {
                                text.Append("\n\n");
                            }

                            text.Append(t.Text);
                            break;
                        case ToolCallContent call:
                            calls.Add(call);
                            break;

                        // An assistant turn carries text and tool calls only; anything else has
                        // no assistant-side input form on this endpoint and is dropped.
                    }
                }

                if (text.Length > 0)
                {
                    input.Add(new JsonObject { ["role"] = "assistant", ["content"] = text.ToString() });
                }

                foreach (ToolCallContent call in calls)
                {
                    input.Add(new JsonObject
                    {
                        ["type"] = "function_call",
                        ["call_id"] = call.Id,
                        ["name"] = call.Name,

                        // A JSON-encoded STRING; an empty or cut-off argument list replays as {}.
                        ["arguments"] = ParseToolInputOrEmpty(call.InputJson).ToJsonString(),
                    });
                }
            }
            else
            {
                // Tool results first (they answer the preceding assistant turn), then the rest of
                // the user turn — the same order the Chat Completions serialiser uses.
                var parts = new JsonArray();
                foreach (MessageContent block in inbound.Content)
                {
                    switch (block)
                    {
                        case ToolResultContent result:
                            input.Add(new JsonObject
                            {
                                ["type"] = "function_call_output",
                                ["call_id"] = result.ToolCallId,
                                ["output"] = result.Content,
                            });
                            break;
                        default:
                            parts.Add(BuildUserPart(block));
                            break;
                    }
                }

                if (parts.Count == 1 && parts[0]!["type"]!.GetValue<string>() == "input_text")
                {
                    input.Add(new JsonObject { ["role"] = "user", ["content"] = parts[0]!["text"]!.GetValue<string>() });
                }
                else if (parts.Count > 0)
                {
                    input.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
                }
            }
        }

        return input;
    }

    private static JsonNode BuildUserPart(MessageContent block) => block switch
    {
        TextContent text => new JsonObject
        {
            ["type"] = "input_text",
            ["text"] = text.Text,
        },

        ImageContent { Source: InlineImage img } => new JsonObject
        {
            ["type"] = "input_image",
            ["image_url"] = $"data:{img.MimeType};base64,{Convert.ToBase64String(img.Data)}",
        },

        ImageContent { Source: UrlImage url } => new JsonObject
        {
            ["type"] = "input_image",
            ["image_url"] = url.Url,
        },

        ImageContent { Source: ManagedImage } =>
            throw new InvalidOperationException(
                "The OpenAI Responses provider does not support managed file references. Use InlineImage or UrlImage."),

        _ => throw new InvalidOperationException($"Unsupported content block type: {block.GetType().Name}."),
    };
}
