using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nosedive.Core.Protocol;

/// <summary>A task id is an integer or a string on the wire; it goes back exactly as it came.</summary>
[JsonConverter(typeof(TaskIdConverter))]
public readonly record struct TaskId
{
    private TaskId(long? number, string? text)
    {
        Number = number;
        Text = text;
    }

    public long? Number { get; }
    public string? Text { get; }

    public static TaskId From(long number) => new(number, null);
    public static TaskId From(string text) => new(null, text);

    public override string ToString() => Number?.ToString(CultureInfo.InvariantCulture) ?? Text ?? "";
}

internal sealed class TaskIdConverter : JsonConverter<TaskId>
{
    public override TaskId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number => TaskId.From(reader.GetInt64()),
            JsonTokenType.String => TaskId.From(reader.GetString()!),
            _ => throw new JsonException("task_id must be an integer or a string"),
        };

    public override void Write(Utf8JsonWriter writer, TaskId value, JsonSerializerOptions options)
    {
        if (value.Number is { } n)
        {
            writer.WriteNumberValue(n);
        }
        else
        {
            writer.WriteStringValue(value.Text);
        }
    }
}
