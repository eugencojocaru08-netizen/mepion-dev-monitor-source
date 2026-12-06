using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevMonitor.Core.Model;

/// <summary>Where an observed value comes from. Local Git and GitHub data are never mixed.</summary>
public enum DataSource
{
    LocalGit,
    GitHub,
    Inferred,
    Unavailable,
}

/// <summary>
/// A single observed value with its provenance. A failed read is <see cref="DataSource.Unavailable"/>
/// and carries an error; it never silently becomes a default such as 0 or false.
/// Serialized as { value, source, observedAt, error } with value null when unavailable.
/// </summary>
[JsonConverter(typeof(ObservedJsonConverterFactory))]
public sealed record Observed<T>
{
    internal Observed(T? value, DataSource source, DateTimeOffset observedAt, string? error)
    {
        RawValue = value;
        Source = source;
        ObservedAt = observedAt;
        Error = error;
    }

    internal T? RawValue { get; }

    /// <summary>The value; only meaningful when <see cref="IsAvailable"/> is true.</summary>
    public T? Value => IsAvailable
        ? RawValue
        : throw new InvalidOperationException($"Value is unavailable: {Error}");

    public DataSource Source { get; }

    public DateTimeOffset ObservedAt { get; }

    public string? Error { get; }

    public bool IsAvailable => Source != DataSource.Unavailable;

    public bool TryGetValue(out T? value)
    {
        value = RawValue;
        return IsAvailable;
    }

    public Observed<TResult> Map<TResult>(Func<T?, TResult> map) => IsAvailable
        ? new Observed<TResult>(map(RawValue), Source, ObservedAt, null)
        : new Observed<TResult>(default, DataSource.Unavailable, ObservedAt, Error);
}

public static class Observed
{
    public static Observed<T> FromLocalGit<T>(T value, DateTimeOffset observedAt) =>
        new(value, DataSource.LocalGit, observedAt, null);

    public static Observed<T> FromGitHub<T>(T value, DateTimeOffset observedAt) =>
        new(value, DataSource.GitHub, observedAt, null);

    public static Observed<T> Inferred<T>(T value, DateTimeOffset observedAt) =>
        new(value, DataSource.Inferred, observedAt, null);

    public static Observed<T> Unavailable<T>(string error, DateTimeOffset observedAt) =>
        new(default, DataSource.Unavailable, observedAt, error);
}

public sealed class ObservedJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Observed<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(
            typeof(ObservedJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    private sealed class ObservedJsonConverter<T> : JsonConverter<Observed<T>>
    {
        public override Observed<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("Expected an object for Observed<T>.");
            }

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            var source = Enum.Parse<DataSource>(
                Property(root, "source")?.GetString() ?? nameof(DataSource.Unavailable), ignoreCase: true);
            var observedAt = Property(root, "observedAt")?.GetDateTimeOffset() ?? default;
            var error = Property(root, "error") is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;
            if (source == DataSource.Unavailable)
            {
                return new Observed<T>(default, source, observedAt, error ?? "indisponibil");
            }

            var value = Property(root, "value") is { } v ? v.Deserialize<T>(options) : default;
            return new Observed<T>(value, source, observedAt, null);
        }

        public override void Write(Utf8JsonWriter writer, Observed<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(Name(options, "value"));
            if (value.IsAvailable)
            {
                JsonSerializer.Serialize(writer, value.RawValue, options);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WritePropertyName(Name(options, "source"));
            writer.WriteStringValue(value.Source.ToString());
            writer.WritePropertyName(Name(options, "observedAt"));
            writer.WriteStringValue(value.ObservedAt);
            if (value.Error is not null)
            {
                writer.WritePropertyName(Name(options, "error"));
                writer.WriteStringValue(value.Error);
            }

            writer.WriteEndObject();
        }

        private static string Name(JsonSerializerOptions options, string name) =>
            options.PropertyNamingPolicy?.ConvertName(name) ?? name;

        private static JsonElement? Property(JsonElement root, string name)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value;
                }
            }

            return null;
        }
    }
}
