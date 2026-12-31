// Copyright (c) 2026 Physalia Contributors
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Physalia.Core.Common;
using Physalia.Core.Config;
using Physalia.Core.ConvoInstruct;
using Physalia.Core.Models.Defaults;
using Physalia.Core.Models.Named;
using Physalia.Core.Providers.Named;
using Physalia.Core.Providers.OpenAiResponses;
using Xunit;

namespace Physalia.Core.Tests.Providers.OpenAiResponses;

public class OpenAIResponsesProviderTests
{
    private const string OpenAI = "https://api.openai.com/v1";

    private sealed class Testable : OpenAIResponsesProtocolProvider
    {
        public JsonObject Build(OpenAICompatibleConfig config, Conversation conversation, IReadOnlyList<LlmToolDefinition>? tools = null)
            => BuildRequestBody(conversation, "be terse", config, tools);

        public IAsyncEnumerable<Result<LlmResponseChunk, LlmError>> Parse(Stream stream)
            => ParseSseStreamAsync(stream, CancellationToken.None);
    }

    private static readonly IReadOnlyList<LlmToolDefinition> OneTool = new[]
    {
        new LlmToolDefinition("srv__get_weather", "Weather for a city.", """{"type":"object","properties":{"city":{"type":"string"}}}"""),
    };

    private static Conversation UserSays(string text) =>
        Conversation.Empty.Append(new ConversationMessage(Role.User, text));

    private static async Task<List<Result<LlmResponseChunk, LlmError>>> Parse(params string[] events)
    {
        var sb = new StringBuilder();
        foreach (string e in events)
        {
            using var doc = JsonDocument.Parse(e);
            sb.Append("event: ").Append(doc.RootElement.GetProperty("type").GetString()).Append('\n');
            sb.Append("data: ").Append(e).Append("\n\n");
        }

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
        var results = new List<Result<LlmResponseChunk, LlmError>>();
        await foreach (var r in new Testable().Parse(stream))
        {
            results.Add(r);
        }

        return results;
    }

    private static LlmResponseChunk Ok(Result<LlmResponseChunk, LlmError> r)
    {
        Assert.True(r.IsOk(out LlmResponseChunk? chunk, out _));
        return chunk!;
    }

    private static string Text(IEnumerable<Result<LlmResponseChunk, LlmError>> rs) =>
        string.Concat(rs.Select(r => Ok(r).ContentDelta));

    // ---- routing -------------------------------------------------------------------------

    [Theory]
    [InlineData("gpt-6.3-astra", OpenAI, true)]
    [InlineData("gpt-6-astra", OpenAI, true)]
    [InlineData("gpt-6.1-sol", OpenAI, true)]
    [InlineData("gpt-6.2-sol", "https://api.openai.com/v1/", true)]
    [InlineData("gpt-6-sol", OpenAI, false)]
    [InlineData("gpt-6.1-terra", OpenAI, false)]
    [InlineData("gpt-5.5", OpenAI, false)]
    [InlineData("openai/gpt-6.3-astra", "https://openrouter.ai/api/v1", false)]
    [InlineData("gpt-6.3-astra", "https://myres.openai.azure.com/openai/v1", false)]
    [InlineData("deepseek-v4", "https://api.deepseek.com/v1", false)]
    public void RequiresResponsesApi_OnlyResponsesOnlyModelsOnOpenAI(string model, string baseUrl, bool expected)
        => Assert.Equal(expected, OpenAIModelDefaults.RequiresResponsesApi(model, baseUrl));

    [Fact]
    public void Factory_RoutesAstraOnOpenAIToResponsesProvider()
    {
        Assert.IsType<OpenAIResponsesProvider>(
            LlmProviderFactory.GetProvider(new OpenAICompatibleConfig("gpt-6.3-astra", BaseUrl: OpenAI)));
        Assert.IsType<OpenAICompatibleProvider>(
            LlmProviderFactory.GetProvider(new OpenAICompatibleConfig("gpt-6-sol", BaseUrl: OpenAI)));
    }

    // ---- request body --------------------------------------------------------------------

    [Fact]
    public void Build_BasicShape()
    {
        JsonObject body = new Testable().Build(
            new OpenAICompatibleConfig("gpt-6.3-astra", MaxTokens: 9000, Temperature: 0.3f, ReasoningEffort: "high"),
            UserSays("hi"),
            OneTool);

        Assert.Equal("gpt-6.3-astra", body["model"]!.GetValue<string>());
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.False(body["store"]!.GetValue<bool>());
        Assert.Equal("be terse", body["instructions"]!.GetValue<string>());
        Assert.Equal(9000, body["max_output_tokens"]!.GetValue<int>());
        Assert.Equal("high", body["reasoning"]!["effort"]!.GetValue<string>());
        Assert.Equal("auto", body["reasoning"]!["summary"]!.GetValue<string>());
        Assert.Null(body["temperature"]);
        Assert.Null(body["messages"]);
        Assert.Null(body["max_tokens"]);

        JsonNode tool = body["tools"]![0]!;
        Assert.Equal("function", tool["type"]!.GetValue<string>());
        Assert.Equal("srv__get_weather", tool["name"]!.GetValue<string>());
        Assert.Equal("object", tool["parameters"]!["type"]!.GetValue<string>());
        Assert.False(tool["strict"]!.GetValue<bool>());
        Assert.Null(tool["function"]);

        JsonNode user = body["input"]![0]!;
        Assert.Equal("user", user["role"]!.GetValue<string>());
        Assert.Equal("hi", user["content"]!.GetValue<string>());
    }

    [Fact]
    public void Build_NoEffort_OmitsEffortKeepsSummary()
    {
        JsonObject body = new Testable().Build(new OpenAICompatibleConfig("gpt-6.3-astra"), UserSays("hi"));

        Assert.Null(body["reasoning"]!["effort"]);
        Assert.Null(body["tools"]);
    }

    [Fact]
    public void Build_ToolRound_SerialisesCallsAndOutputsInOrder()
    {
        Conversation conversation = UserSays("weather in Oslo?")
            .Append(new ConversationMessage(Role.Assistant, new MessageContent[]
            {
                new TextContent("<think>need the tool</think>\n\nChecking."),
                new ToolCallContent("call_1", "srv__get_weather", """{"city":"Oslo"}"""),
                new ToolCallContent("call_2", "srv__get_weather", string.Empty),
            }))
            .Append(new ConversationMessage(Role.User, new MessageContent[]
            {
                new ToolResultContent("call_1", "rain"),
                new ToolResultContent("call_2", "snow"),
                new TextContent("thanks"),
            }));

        JsonArray input = new Testable().Build(new OpenAICompatibleConfig("gpt-6.3-astra"), conversation, OneTool)["input"]!.AsArray();

        Assert.Equal(7, input.Count);
        Assert.Equal("assistant", input[1]!["role"]!.GetValue<string>());
        Assert.DoesNotContain("<think", input[1]!["content"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Checking.", input[1]!["content"]!.GetValue<string>(), StringComparison.Ordinal);

        Assert.Equal("function_call", input[2]!["type"]!.GetValue<string>());
        Assert.Equal("call_1", input[2]!["call_id"]!.GetValue<string>());
        Assert.Equal("srv__get_weather", input[2]!["name"]!.GetValue<string>());
        Assert.Equal("Oslo", JsonNode.Parse(input[2]!["arguments"]!.GetValue<string>())!["city"]!.GetValue<string>());
        Assert.Equal("{}", input[3]!["arguments"]!.GetValue<string>());

        Assert.Equal("function_call_output", input[4]!["type"]!.GetValue<string>());
        Assert.Equal("call_1", input[4]!["call_id"]!.GetValue<string>());
        Assert.Equal("rain", input[4]!["output"]!.GetValue<string>());
        Assert.Equal("call_2", input[5]!["call_id"]!.GetValue<string>());

        // The user's text after the results is NOT dropped.
        Assert.Equal("thanks", input[6]!["content"]!.GetValue<string>());
    }

    [Fact]
    public void Build_ToolResultsThenText_TextFollowsResults()
    {
        Conversation conversation = UserSays("go")
            .Append(new ConversationMessage(Role.Assistant, new MessageContent[] { new ToolCallContent("c", "t", "{}") }))
            .Append(new ConversationMessage(Role.User, new MessageContent[] { new ToolResultContent("c", "ok"), new TextContent("more") }));

        JsonArray input = new Testable().Build(new OpenAICompatibleConfig("gpt-6.3-astra"), conversation)["input"]!.AsArray();

        Assert.Equal("function_call_output", input[2]!["type"]!.GetValue<string>());
        Assert.Equal("more", input[3]!["content"]!.GetValue<string>());
    }

    [Fact]
    public void Build_InlineImage_BecomesInputImageDataUrl()
    {
        Conversation conversation = Conversation.Empty.Append(new ConversationMessage(Role.User, new MessageContent[]
        {
            new TextContent("what is this?"),
            new ImageContent(new InlineImage(new byte[] { 1, 2, 3 }, "image/png")),
        }));

        JsonArray parts = new Testable().Build(new OpenAICompatibleConfig("gpt-6.3-astra"), conversation)["input"]![0]!["content"]!.AsArray();

        Assert.Equal("input_text", parts[0]!["type"]!.GetValue<string>());
        Assert.Equal("input_image", parts[1]!["type"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64,AQID", parts[1]!["image_url"]!.GetValue<string>());
    }

    // ---- stream parser -------------------------------------------------------------------

    [Fact]
    public async Task Parse_ReasoningThenText_InlineThinkTagsAndUsage()
    {
        var rs = await Parse(
            """{"type":"response.created","response":{"id":"r1"}}""",
            """{"type":"response.reasoning_summary_part.added","summary_index":0}""",
            """{"type":"response.reasoning_summary_text.delta","delta":"Plan A."}""",
            """{"type":"response.reasoning_summary_part.added","summary_index":1}""",
            """{"type":"response.reasoning_summary_text.delta","delta":"Plan B."}""",
            """{"type":"response.output_text.delta","delta":"PONG"}""",
            """{"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":100,"input_tokens_details":{"cached_tokens":40},"output_tokens":7}}}""");

        string text = Text(rs);
        Assert.StartsWith(ThinkingTags.Open, text, StringComparison.Ordinal);
        Assert.Contains("Plan A.\n\nPlan B.", text, StringComparison.Ordinal);
        Assert.Equal("PONG", ThinkingTags.Strip(text).Trim());

        LlmResponseChunk last = Ok(rs[^1]);
        Assert.True(last.IsLast);
        Assert.Equal("stop", last.StopReason);
        Assert.Equal(60, last.Usage!.InputTokens);
        Assert.Equal(40, last.Usage.CacheReadTokens);
        Assert.Equal(7, last.Usage.OutputTokens);
    }

    [Fact]
    public async Task Parse_FunctionCalls_AccumulateAndDoneIsAuthoritative()
    {
        var rs = await Parse(
            """{"type":"response.output_item.added","output_index":1,"item":{"type":"function_call","id":"fc_1","call_id":"call_A","name":"srv__get_weather","arguments":""}}""",
            """{"type":"response.function_call_arguments.delta","output_index":1,"item_id":"fc_1","delta":"{\"city\":"}""",
            """{"type":"response.function_call_arguments.delta","output_index":1,"item_id":"fc_1","delta":"\"Oslo\"}"}""",
            """{"type":"response.output_item.added","output_index":2,"item":{"type":"function_call","id":"fc_2","call_id":"call_B","name":"t2","arguments":""}}""",
            """{"type":"response.output_item.done","output_index":2,"item":{"type":"function_call","id":"fc_2","call_id":"call_B","name":"t2","arguments":"{\"x\":1}"}}""",
            """{"type":"response.completed","response":{"status":"completed"}}""");

        LlmResponseChunk last = Ok(rs[^1]);
        Assert.Equal("tool_calls", last.StopReason);
        Assert.Equal(2, last.ToolCalls!.Count);
        Assert.Equal("call_A", last.ToolCalls[0].Id);
        Assert.Equal("srv__get_weather", last.ToolCalls[0].Name);
        Assert.Equal("""{"city":"Oslo"}""", last.ToolCalls[0].InputJson);
        Assert.Equal("call_B", last.ToolCalls[1].Id);
        Assert.Equal("""{"x":1}""", last.ToolCalls[1].InputJson);
    }

    [Fact]
    public async Task Parse_IncompleteAtTokenLimit_IsTruncation()
    {
        var rs = await Parse(
            """{"type":"response.reasoning_summary_text.delta","delta":"thinking"}""",
            """{"type":"response.incomplete","response":{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}}""");

        LlmResponseChunk last = Ok(rs[^1]);
        Assert.True(StopReasons.IsTruncation(last.StopReason));
        Assert.EndsWith(ThinkingTags.Close, Text(rs), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_Refusal_ReportsRefusal()
    {
        var rs = await Parse(
            """{"type":"response.refusal.delta","delta":"I can't help with that."}""",
            """{"type":"response.completed","response":{"status":"completed"}}""");

        Assert.True(StopReasons.IsRefusal(Ok(rs[^1]).StopReason));
    }

    [Fact]
    public async Task Parse_Failed_YieldsError()
    {
        var rs = await Parse(
            """{"type":"response.output_text.delta","delta":"par"}""",
            """{"type":"response.failed","response":{"status":"failed","error":{"code":"rate_limit_exceeded","message":"slow down"}}}""");

        Assert.True(rs[^1].IsErr(out LlmError? err, out _));
        Assert.Equal(LlmErrorKind.RateLimit, err!.Kind);
        Assert.Contains("slow down", err.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_ErrorEvent_YieldsError()
    {
        var rs = await Parse("""{"type":"error","code":"server_error","message":"boom"}""");

        Assert.True(rs[^1].IsErr(out LlmError? err, out _));
        Assert.Contains("boom", err!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parse_StreamEndsWithoutTerminalEvent_IsAnError()
    {
        var rs = await Parse("""{"type":"response.output_text.delta","delta":"half an ans"}""");

        Assert.True(rs[^1].IsErr(out _, out _));
    }
}
