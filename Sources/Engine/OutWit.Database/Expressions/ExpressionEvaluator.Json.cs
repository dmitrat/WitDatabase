using System.Text.Json;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Values;

namespace OutWit.Database.Expressions;

/// <summary>
/// JSON function implementations: JSON_VALUE, JSON_QUERY, JSON_EXTRACT, JSON_SET, etc.
/// </summary>
public sealed partial class ExpressionEvaluator
{
    #region JSON_VALUE / JSON_QUERY / JSON_EXTRACT

    /// <summary>
    /// Evaluates JSON_EXTRACT(json, path) - extracts any JSON value at path.
    /// Returns scalar values as their SQL type, objects/arrays as JSON.
    /// </summary>
    private static WitSqlValue EvaluateJsonExtract(WitSqlValue[] args)
    {
        if (args.Length < 2 || args[0].IsNull || args[1].IsNull)
            return WitSqlValue.Null;

        var json = EnsureJson(args[0]);
        if (json.IsNull)
            return WitSqlValue.Null;

        var path = args[1].AsString();
        return json.JsonExtract(path);
    }

    /// <summary>
    /// Evaluates JSON_VALUE(json, path) - extracts scalar value as SQL type.
    /// Returns NULL for objects/arrays (unlike JSON_EXTRACT which returns them as JSON).
    /// </summary>
    private static WitSqlValue EvaluateJsonValue(WitSqlValue[] args)
    {
        var result = EvaluateJsonExtract(args);
        
        // JSON_VALUE returns NULL for non-scalar values (objects/arrays)
        if (result.Type == Types.WitSqlType.Json)
            return WitSqlValue.Null;

        return result;
    }

    /// <summary>
    /// Evaluates JSON_QUERY(json, path) - extracts object/array as JSON string.
    /// Returns NULL for scalar values (unlike JSON_EXTRACT which returns them as-is).
    /// </summary>
    private static WitSqlValue EvaluateJsonQuery(WitSqlValue[] args)
    {
        var result = EvaluateJsonExtract(args);
        
        // JSON_QUERY returns NULL for scalar values, returns JSON for objects/arrays
        if (result.Type != Types.WitSqlType.Json)
            return WitSqlValue.Null;

        // Return as text (JSON string representation)
        return WitSqlValue.FromText(result.AsString());
    }

    #endregion

    #region JSON_TYPE

    /// <summary>
    /// Evaluates JSON_TYPE(json) - returns the type of JSON value.
    /// Returns: "null", "boolean", "number", "string", "array", "object".
    /// </summary>
    private static WitSqlValue EvaluateJsonType(WitSqlValue[] args)
    {
        if (args.Length < 1 || args[0].IsNull)
            return WitSqlValue.FromText("null");

        var json = EnsureJson(args[0]);
        if (json.IsNull)
            return WitSqlValue.FromText("null");

        return WitSqlValue.FromText(json.JsonType());
    }

    #endregion

    #region JSON_ARRAY_LENGTH

    /// <summary>
    /// Evaluates JSON_ARRAY_LENGTH(json) - returns length of JSON array.
    /// Returns NULL if not an array.
    /// </summary>
    private static WitSqlValue EvaluateJsonArrayLength(WitSqlValue[] args)
    {
        if (args.Length < 1 || args[0].IsNull)
            return WitSqlValue.Null;

        var json = EnsureJson(args[0]);
        if (json.IsNull)
            return WitSqlValue.Null;

        return json.JsonArrayLength();
    }

    #endregion

    #region JSON_VALID

    /// <summary>
    /// Evaluates JSON_VALID(string) - checks if string is valid JSON.
    /// Returns TRUE if valid, FALSE otherwise.
    /// </summary>
    private static WitSqlValue EvaluateJsonValid(WitSqlValue[] args)
    {
        if (args.Length < 1 || args[0].IsNull)
            return WitSqlValue.False;

        var str = args[0].AsString();
        try
        {
            using var doc = JsonDocument.Parse(str);
            return WitSqlValue.True;
        }
        catch
        {
            return WitSqlValue.False;
        }
    }

    #endregion

    #region JSON_SET / JSON_INSERT / JSON_REPLACE / JSON_REMOVE

    /// <summary>
    /// Evaluates JSON_SET(json, path, value [, path, value...]) - sets the value at each path (creates if not
    /// exists, replaces if exists).
    /// </summary>
    private static WitSqlValue EvaluateJsonSet(WitSqlValue[] args)
    {
        return ModifyJson(args, insertOnly: false, replaceOnly: false);
    }

    /// <summary>
    /// Evaluates JSON_INSERT(json, path, value [, path, value...]) - inserts the value at each path only if not
    /// exists.
    /// </summary>
    private static WitSqlValue EvaluateJsonInsert(WitSqlValue[] args)
    {
        return ModifyJson(args, insertOnly: true, replaceOnly: false);
    }

    /// <summary>
    /// Evaluates JSON_REPLACE(json, path, value [, path, value...]) - replaces the value at each path only if
    /// exists.
    /// </summary>
    private static WitSqlValue EvaluateJsonReplace(WitSqlValue[] args)
    {
        return ModifyJson(args, insertOnly: false, replaceOnly: true);
    }

    /// <summary>
    /// Evaluates JSON_REMOVE(json, path [, path...]) - removes the value at each path, one after the other.
    /// </summary>
    private static WitSqlValue EvaluateJsonRemove(WitSqlValue[] args)
    {
        return ChangeJson(args, 1, static (steps, _, root) => new JsonPathEditor(steps).Remove(root));
    }

    #endregion

    #region JSON_ARRAY / JSON_OBJECT

    /// <summary>
    /// Evaluates JSON_ARRAY(values...) - creates JSON array from arguments.
    /// </summary>
    private static WitSqlValue EvaluateJsonArray(WitSqlValue[] args)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);

        writer.WriteStartArray();
        foreach (var arg in args)
        {
            WriteJsonValue(writer, arg);
        }
        writer.WriteEndArray();
        writer.Flush();

        var jsonStr = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        return WitSqlValue.FromJsonString(jsonStr);
    }

    /// <summary>
    /// Evaluates JSON_OBJECT(key1, value1, key2, value2, ...) - creates JSON object from key-value pairs.
    /// </summary>
    private static WitSqlValue EvaluateJsonObject(WitSqlValue[] args)
    {
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);

        writer.WriteStartObject();
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i].IsNull)
                throw new InvalidOperationException("JSON_OBJECT: the name of a property is NULL.");

            var key = args[i].AsString();
            var value = args[i + 1];
            writer.WritePropertyName(key);
            WriteJsonValue(writer, value);
        }
        writer.WriteEndObject();
        writer.Flush();

        var jsonStr = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        return WitSqlValue.FromJsonString(jsonStr);
    }

    #endregion

    #region JSON Helpers

    /// <summary>
    /// Ensures a value is in JSON format. Parses text as JSON if needed.
    /// </summary>
    private static WitSqlValue EnsureJson(WitSqlValue value)
    {
        if (value.Type == Types.WitSqlType.Json)
            return value;

        if (value.Type == Types.WitSqlType.Text)
        {
            try
            {
                var str = value.AsString();
                return WitSqlValue.FromJsonString(str);
            }
            catch
            {
                return WitSqlValue.Null;
            }
        }

        return WitSqlValue.Null;
    }

    /// <summary>
    /// The arguments for the functions that put values into a document, in which an object or an array out
    /// of <c>JSON_QUERY</c> is JSON again. The function answers a text, and a text is written between
    /// quotation marks.
    /// </summary>
    private static WitSqlValue[] WithJsonParts(WitSqlExpressionFunctionCall func, WitSqlValue[] args)
    {
        return args
            .Select((arg, index) => arg.Type == Types.WitSqlType.Text && IsJsonQuery(func.Arguments![index])
                ? EnsureJson(arg)
                : arg)
            .ToArray();
    }

    private static bool IsJsonQuery(WitSqlExpression expression) =>
        expression is WitSqlExpressionFunctionCall call
        && call.FunctionName.Equals("JSON_QUERY", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes the values behind the document at the paths before them.
    /// </summary>
    private static WitSqlValue ModifyJson(WitSqlValue[] args, bool insertOnly, bool replaceOnly)
    {
        return ChangeJson(args, 2, (steps, value, root) => new JsonPathEditor(steps).Set(
            root,
            writer => WriteJsonValue(writer, value),
            replace: !insertOnly,
            create: !replaceOnly));
    }

    /// <summary>
    /// Changes a document at each of the paths behind it, one after the other.
    /// </summary>
    /// <param name="args">The document, then a path, with a value behind it where <paramref name="step"/> is two.</param>
    /// <param name="step">How many arguments one change takes.</param>
    /// <param name="change">What makes the changed document of the steps of a path, the value and the document.</param>
    /// <returns>
    /// The document; NULL when it is NULL or no JSON, or when a path is NULL. A text that is no path, the
    /// empty one too, changes nothing.
    /// </returns>
    private static WitSqlValue ChangeJson(
        WitSqlValue[] args,
        int step,
        Func<IReadOnlyList<JsonPathStep>, WitSqlValue, JsonElement, string> change)
    {
        var result = args[0];

        for (var i = 1; i + step <= args.Length; i += step)
        {
            var json = EnsureJson(result);
            if (json.IsNull || args[i].IsNull)
                return WitSqlValue.Null;

            var path = args[i].AsString();
            if (path.Length == 0 || !JsonPath.TryParse(path, out var steps))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(json.AsString());
                result = WitSqlValue.FromJsonString(change(steps, args[i + step - 1], doc.RootElement));
            }
            catch
            {
                // The path leads to a place where nothing can be changed
            }
        }

        return result;
    }

    /// <summary>
    /// Writes a WitSqlValue as JSON.
    /// </summary>
    private static void WriteJsonValue(Utf8JsonWriter writer, WitSqlValue value)
    {
        if (value.IsNull)
        {
            writer.WriteNullValue();
            return;
        }

        switch (value.Type)
        {
            case Types.WitSqlType.Boolean:
                writer.WriteBooleanValue(value.AsBool());
                break;

            case Types.WitSqlType.Integer:
                writer.WriteNumberValue(value.AsInt64());
                break;

            case Types.WitSqlType.Real:
                writer.WriteNumberValue(value.AsDouble());
                break;

            case Types.WitSqlType.Decimal:
                writer.WriteNumberValue(value.AsDecimal());
                break;

            case Types.WitSqlType.Text:
                writer.WriteStringValue(value.AsString());
                break;

            case Types.WitSqlType.Json:
                // Write JSON inline
                var jsonStr = value.AsString();
                using (var innerDoc = JsonDocument.Parse(jsonStr))
                {
                    innerDoc.RootElement.WriteTo(writer);
                }
                break;

            case Types.WitSqlType.Guid:
                writer.WriteStringValue(value.AsGuid().ToString());
                break;

            case Types.WitSqlType.DateTime:
                writer.WriteStringValue(value.AsDateTime().ToString("o"));
                break;

            case Types.WitSqlType.DateOnly:
                writer.WriteStringValue(value.AsDateOnly().ToString("yyyy-MM-dd"));
                break;

            case Types.WitSqlType.TimeOnly:
                writer.WriteStringValue(value.AsTimeOnly().ToString("HH:mm:ss"));
                break;

            case Types.WitSqlType.TimeSpan:
                writer.WriteStringValue(value.AsTimeSpan().ToString());
                break;

            case Types.WitSqlType.DateTimeOffset:
                writer.WriteStringValue(value.AsDateTimeOffset().ToString("o"));
                break;

            case Types.WitSqlType.Blob:
                writer.WriteStringValue(Convert.ToBase64String(value.AsBlob()));
                break;

            default:
                writer.WriteStringValue(value.AsString());
                break;
        }
    }

    #endregion
}
