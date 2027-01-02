using System.Text;
using System.Text.Json;
using OutWit.Database.Values;

namespace OutWit.Database.Expressions;

/// <summary>
/// Writes a JSON document again with one value set or removed.
/// </summary>
/// <param name="steps">The path to the value.</param>
internal sealed class JsonPathEditor(IReadOnlyList<JsonPathStep> steps)
{
    #region Functions

    /// <summary>
    /// Sets the value at the path.
    /// </summary>
    /// <param name="root">The document.</param>
    /// <param name="writeValue">Writes the new value.</param>
    /// <param name="replace">Whether a value that is there is replaced.</param>
    /// <param name="create">
    /// Whether a value that is not there is added, with the objects and arrays that lead to it. An
    /// element can be added at the end of an array and not further.
    /// </param>
    /// <returns>The document as text.</returns>
    public string Set(JsonElement root, Action<Utf8JsonWriter> writeValue, bool replace, bool create)
    {
        return Write(writer => Set(writer, root, 0, writeValue, replace, create));
    }

    /// <summary>
    /// Removes the value at the path.
    /// </summary>
    /// <param name="root">The document.</param>
    /// <returns>The document as text; the JSON null where the path is the root.</returns>
    public string Remove(JsonElement root)
    {
        return Write(writer =>
        {
            if (steps.Count == 0)
                writer.WriteNullValue();
            else
                Remove(writer, root, 0);
        });
    }

    #endregion

    #region Tools

    private void Set(
        Utf8JsonWriter writer,
        JsonElement current,
        int depth,
        Action<Utf8JsonWriter> writeValue,
        bool replace,
        bool create)
    {
        if (depth == steps.Count)
        {
            if (replace)
                writeValue(writer);
            else
                current.WriteTo(writer);

            return;
        }

        var step = steps[depth];

        if (step.Name != null && current.ValueKind == JsonValueKind.Object)
        {
            var found = false;

            writer.WriteStartObject();
            foreach (var property in current.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);

                if (property.NameEquals(step.Name))
                {
                    found = true;
                    Set(writer, property.Value, depth + 1, writeValue, replace, create);
                }
                else
                {
                    property.Value.WriteTo(writer);
                }
            }

            if (!found && create && CanCreate(depth + 1))
            {
                writer.WritePropertyName(step.Name);
                Create(writer, depth + 1, writeValue);
            }

            writer.WriteEndObject();
        }
        else if (step.Name == null && current.ValueKind == JsonValueKind.Array)
        {
            var index = 0;

            writer.WriteStartArray();
            foreach (var item in current.EnumerateArray())
            {
                if (index++ == step.Index)
                    Set(writer, item, depth + 1, writeValue, replace, create);
                else
                    item.WriteTo(writer);
            }

            if (index == step.Index && create && CanCreate(depth + 1))
                Create(writer, depth + 1, writeValue);

            writer.WriteEndArray();
        }
        else
        {
            // The path goes into something that has no such parts.
            current.WriteTo(writer);
        }
    }

    /// <summary>
    /// Whether everything below a step can be made: a new array begins with its first element.
    /// </summary>
    private bool CanCreate(int depth)
    {
        return steps.Skip(depth).All(step => step.Name != null || step.Index == 0);
    }

    private void Create(Utf8JsonWriter writer, int depth, Action<Utf8JsonWriter> writeValue)
    {
        if (depth == steps.Count)
        {
            writeValue(writer);
            return;
        }

        if (steps[depth].Name is { } name)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(name);
            Create(writer, depth + 1, writeValue);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteStartArray();
            Create(writer, depth + 1, writeValue);
            writer.WriteEndArray();
        }
    }

    private void Remove(Utf8JsonWriter writer, JsonElement current, int depth)
    {
        var step = steps[depth];
        var isLast = depth == steps.Count - 1;

        if (step.Name != null && current.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in current.EnumerateObject())
            {
                var isStep = property.NameEquals(step.Name);
                if (isStep && isLast)
                    continue;

                writer.WritePropertyName(property.Name);

                if (isStep)
                    Remove(writer, property.Value, depth + 1);
                else
                    property.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }
        else if (step.Name == null && current.ValueKind == JsonValueKind.Array)
        {
            var index = 0;

            writer.WriteStartArray();
            foreach (var item in current.EnumerateArray())
            {
                if (index++ != step.Index)
                    item.WriteTo(writer);
                else if (!isLast)
                    Remove(writer, item, depth + 1);
            }

            writer.WriteEndArray();
        }
        else
        {
            current.WriteTo(writer);
        }
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);

        write(writer);
        writer.Flush();

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    #endregion
}
