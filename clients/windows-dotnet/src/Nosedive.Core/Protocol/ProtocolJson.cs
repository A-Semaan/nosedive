using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nosedive.Core.Protocol;

/// <summary>JSON settings and the envelope codec for protocol v1 text frames.</summary>
public static class ProtocolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = false,
    };

    /// <summary>Like <see cref="Options"/>, but rejects properties our records don't model (used by tests).</summary>
    public static readonly JsonSerializerOptions Strict = new(Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>One envelope <c>{type, id, session, ts, data}</c> as UTF-8 JSON text.</summary>
    public static string Encode<T>(string type, string? session, double ts, string id, T data)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("type", type);
            w.WriteString("id", id);
            if (session is null)
            {
                w.WriteNull("session");
            }
            else
            {
                w.WriteString("session", session);
            }

            w.WriteNumber("ts", Math.Max(0, ts));
            w.WritePropertyName("data");
            JsonSerializer.Serialize(w, data, Options);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Parse one brain text frame into its envelope and typed payload.</summary>
    public static BrainMessage Decode(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ProtocolException("envelope is not an object");
        }

        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()!
            : throw new ProtocolException("envelope has no type");
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new ProtocolException($"{type}: data is not an object");
        }

        var envelope = new EnvelopeHeader(
            type,
            root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
            root.TryGetProperty("session", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null,
            root.TryGetProperty("ts", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetDouble() : 0);

        object? payload = type switch
        {
            EventTypes.SessionCreated => Read<SessionCreated>(data),
            EventTypes.LabelUpdated => Read<LabelUpdated>(data),
            EventTypes.Commands => Read<CommandBatch>(data),
            EventTypes.SafetyStarted or EventTypes.SafetyFinished => Read<SafetyEvent>(data),
            EventTypes.ConfirmRequest => Read<ConfirmRequest>(data),
            EventTypes.InkDraw => Read<InkDraw>(data),
            EventTypes.Say => Read<Say>(data),
            EventTypes.TaskUpdated => Read<TaskUpdated>(data),
            EventTypes.ClockReport => Read<ClockReport>(data),
            EventTypes.Error => Read<ErrorPayload>(data),
            EventTypes.LiveState => Read<LiveState>(data),
            EventTypes.LiveTranscript => Read<LiveTranscript>(data),
            EventTypes.LiveActivity => Read<LiveActivity>(data),
            EventTypes.AxQuery => Read<AxQuery>(data),
            _ => null, // a newer brain's event: ignored, never fatal
        };
        return new BrainMessage(envelope, payload, data.Clone());
    }

    public static T Read<T>(JsonElement data, bool strict = false) =>
        data.Deserialize<T>(strict ? Strict : Options)
        ?? throw new ProtocolException($"cannot read {typeof(T).Name}");

    public static string FormatTs(double ts) => ts.ToString("0.000", CultureInfo.InvariantCulture);
}

public sealed record EnvelopeHeader(string Type, string? Id, string? Session, double Ts);

/// <summary>A decoded brain message. <see cref="Payload"/> is null for event types this client doesn't know.</summary>
public sealed record BrainMessage(EnvelopeHeader Envelope, object? Payload, JsonElement RawData)
{
    public string Type => Envelope.Type;
}

public sealed class ProtocolException(string message) : Exception(message);
