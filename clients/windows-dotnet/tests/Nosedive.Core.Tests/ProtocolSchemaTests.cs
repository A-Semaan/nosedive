using System.Text.Json;
using System.Text.Json.Nodes;
using Nosedive.Core.Protocol;

namespace Nosedive.Core.Tests;

/// <summary>
/// Our hand-written records against the upstream schema (protocol/freefall-protocol.v1.json).
/// When upstream changes the protocol, these fail on the sync PR.
/// </summary>
public sealed class ProtocolSchemaTests
{
    private static readonly JsonObject Schema = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocol", "freefall-protocol.v1.json")))!.AsObject();
    private static JsonObject Defs => Schema["$defs"]!.AsObject();

    /// <summary>Schema payload definitions and the record that models each.</summary>
    public static readonly Dictionary<string, Type> Models = new()
    {
        ["SessionCreate"] = typeof(SessionCreate),
        ["Display"] = typeof(Display),
        ["InputTextAppend"] = typeof(InputTextAppend),
        ["AudioEnd"] = typeof(AudioEnd),
        ["MemorySet"] = typeof(MemorySet),
        ["AnswerInsert"] = typeof(AnswerInsert),
        ["DrawEvent"] = typeof(DrawEvent),
        ["CommandResults"] = typeof(CommandResults),
        ["CommandResult"] = typeof(CommandResult),
        ["InputNack"] = typeof(InputNack),
        ["TaskAction"] = typeof(TaskAction),
        ["ConfirmReply"] = typeof(ConfirmReply),
        ["ClientState"] = typeof(ClientState),
        ["FrameMeta"] = typeof(FrameMeta),
        ["LiveStart"] = typeof(LiveStart),
        ["AXElement"] = typeof(AxElement),
        ["AXResult"] = typeof(AxResult),
        ["AXElements"] = typeof(AxElements),
        ["SessionCreated"] = typeof(SessionCreated),
        ["LabelUpdated"] = typeof(LabelUpdated),
        ["Commands"] = typeof(CommandBatch),
        ["WireCommand"] = typeof(WireCommand),
        ["SafetyEvent"] = typeof(SafetyEvent),
        ["ConfirmRequest"] = typeof(ConfirmRequest),
        ["InkDraw"] = typeof(InkDraw),
        ["Say"] = typeof(Say),
        ["TaskUpdated"] = typeof(TaskUpdated),
        ["ClockReport"] = typeof(ClockReport),
        ["Error"] = typeof(ErrorPayload),
        ["LiveState"] = typeof(LiveState),
        ["LiveTranscript"] = typeof(LiveTranscript),
        ["LiveActivity"] = typeof(LiveActivity),
        ["AXQuery"] = typeof(AxQuery),
        ["RoutineStep"] = typeof(RoutineStep),
        ["RoutinePlan"] = typeof(RoutinePlan),
    };

    /// <summary>Payloads we deliberately don't model (features Nosedive doesn't use yet).</summary>
    private static readonly HashSet<string> NotModelled = ["Empty", "RoutinesSet", "BrainEnvelope", "Rect", "Size", "DisplayId"];

    public static TheoryData<string> ModelNames() => [.. Models.Keys];

    [Fact]
    public void Event_lists_match_the_envelope()
    {
        var schemaEvents = Defs["Envelope"]!["properties"]!["type"]!["enum"]!.AsArray().Select(e => e!.GetValue<string>()).ToHashSet();
        var ours = EventTypes.ClientToBrain.Concat(EventTypes.BrainToClient).ToHashSet();
        Assert.Equal(schemaEvents.Order(), ours.Order());
    }

    [Fact]
    public void Every_payload_definition_is_modelled_or_explicitly_skipped()
    {
        var unknown = Defs.Select(d => d.Key).Where(k => k != "Envelope" && !Models.ContainsKey(k) && !NotModelled.Contains(k)).ToList();
        Assert.Empty(unknown);
    }

    [Theory]
    [MemberData(nameof(ModelNames))]
    public void Record_properties_are_exactly_the_schema_properties(string name)
    {
        var props = Defs[name]!["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
        var ours = Models[name].GetProperties()
            .Where(p => p.CanWrite || p.GetSetMethod(true) is not null || p.DeclaringType!.GetConstructors().Any(c => c.GetParameters().Any(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase))))
            .Where(p => p.Name is not "EqualityContract" and not "NoteLines")
            .Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name))
            .ToHashSet();
        Assert.Equal(props.Order(), ours.Order());
    }

    [Theory]
    [MemberData(nameof(ModelNames))]
    public void Every_schema_example_reads_strictly_and_writes_back_the_same(string name)
    {
        if (Defs[name]!["examples"] is not JsonArray examples)
        {
            return;
        }

        foreach (var example in examples)
        {
            var element = JsonSerializer.SerializeToElement(example);
            var value = element.Deserialize(Models[name], ProtocolJson.Strict);
            Assert.NotNull(value);
            var back = JsonNode.Parse(JsonSerializer.Serialize(value, Models[name], ProtocolJson.Options))!;
            Assert.True(JsonNode.DeepEquals(Normalize(example!), Normalize(back)), $"{name}: {example!.ToJsonString()} != {back.ToJsonString()}");
        }
    }

    [Fact]
    public void Required_client_fields_are_filled()
    {
        foreach (var (name, type) in Models)
        {
            if (Defs[name]!["x-direction"]?.GetValue<string>() != "client-to-brain" || Defs[name]!["examples"] is not JsonArray ex)
            {
                continue;
            }

            var required = Defs[name]!["required"]?.AsArray().Select(r => r!.GetValue<string>()) ?? [];
            var written = JsonNode.Parse(JsonSerializer.Serialize(JsonSerializer.SerializeToElement(ex[0]).Deserialize(type, ProtocolJson.Options), type, ProtocolJson.Options))!.AsObject();
            foreach (var r in required)
            {
                Assert.True(written.ContainsKey(r), $"{name} must write {r}");
            }
        }
    }

    [Fact]
    public void Media_header_matches_x_media()
    {
        var media = Schema["x-media"]!;
        Assert.Equal(">BdI", media["header_struct"]!.GetValue<string>());
        Assert.Equal(MediaFrame.HeaderBytes, media["header_bytes"]!.GetValue<int>());
        Assert.Equal("screen_frame", media["kinds"]!["1"]!["name"]!.GetValue<string>());
        Assert.Equal("audio_in", media["kinds"]!["2"]!["name"]!.GetValue<string>());
        Assert.Equal("voice_out", media["kinds"]!["3"]!["name"]!.GetValue<string>());
        // struct.pack(">BdI", 2, 1.5, 7) in Python
        Assert.Equal("023ff800000000000000000007", Convert.ToHexStringLower(MediaFrame.Encode(MediaKind.AudioIn, 1.5, 7, [])));
        var (kind, ts, seq, payload) = MediaFrame.Decode(MediaFrame.Encode(MediaKind.ScreenFrame, 0.25, 17, "jpeg"u8));
        Assert.Equal((MediaKind.ScreenFrame, 0.25, 17u, 4), (kind, ts, seq, payload.Length));
    }

    [Fact]
    public void Modes_and_lists_match()
    {
        Assert.Equal("dry-run", Schema["x-default-mode"]!.GetValue<string>());
        var modes = Schema["x-modes"]!.AsArray().Select(m => m!.GetValue<string>());
        Assert.Equal(modes, Enum.GetValues<SessionMode>().Select(m => m.ToWire()));
        var errors = Schema["x-client-errors"]!.AsArray().Select(m => m!.GetValue<string>()).ToHashSet();
        foreach (var f in typeof(ClientErrors).GetFields())
        {
            Assert.Contains((string)f.GetValue(null)!, errors);
        }
    }

    [Fact]
    public void Envelope_round_trip()
    {
        var text = ProtocolJson.Encode(EventTypes.InputTextAppend, null, 1.25, "c1", new InputTextAppend("hi"));
        Assert.Equal("""{"type":"input.text.append","id":"c1","session":null,"ts":1.25,"data":{"text":"hi"}}""", text);
        var msg = ProtocolJson.Decode("""{"type":"say","id":"e1","session":"s_1","ts":2,"data":{"text":"hello"}}""");
        Assert.Equal(new Say("hello"), msg.Payload);
        Assert.Equal("s_1", msg.Envelope.Session);
        var unknown = ProtocolJson.Decode("""{"type":"future.event","id":"e2","session":"s","ts":0,"data":{"x":1}}""");
        Assert.Null(unknown.Payload);
    }

    [Fact]
    public void Task_ids_go_back_as_they_came()
    {
        Assert.Equal("""{"task_id":3}""", JsonSerializer.Serialize(new TaskAction(TaskId.From(3)), ProtocolJson.Options));
        Assert.Equal("""{"task_id":"t-9"}""", JsonSerializer.Serialize(new TaskAction(TaskId.From("t-9")), ProtocolJson.Options));
    }

    private static JsonNode Normalize(JsonNode n) => n switch
    {
        JsonObject o => new JsonObject(o.Where(p => p.Value is not null).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)Normalize(p.Value!)))),
        JsonArray a => new JsonArray([.. a.Select(x => x is null ? null : Normalize(x))]),
        JsonValue v when v.TryGetValue<double>(out var d) => JsonValue.Create(d),
        _ => n.DeepClone(),
    };
}
