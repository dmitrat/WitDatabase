namespace OutWit.Database.Values;

/// <summary>
/// Reads JSON paths: <c>$.a.b</c>, <c>$.tags[0]</c>, <c>$[1][2]</c>, <c>$."a.b"</c>, <c>$["a.b"]</c>.
/// </summary>
/// <remarks>
/// One reader for the functions that ask and the functions that write. They had one each, and what
/// <c>JSON_VALUE</c> read at <c>$.tags[0]</c> was for <c>JSON_SET</c> a property called <c>tags[0]</c>.
/// </remarks>
internal static class JsonPath
{
    #region Functions

    /// <summary>
    /// Reads a path.
    /// </summary>
    /// <param name="path">The path; the leading <c>$</c> may be left out.</param>
    /// <param name="steps">The steps from the root, none for the root itself.</param>
    /// <returns>False when the text is not a path.</returns>
    public static bool TryParse(string path, out IReadOnlyList<JsonPathStep> steps)
    {
        var result = new List<JsonPathStep>();
        steps = result;

        var position = path.StartsWith('$') ? 1 : 0;

        while (position < path.Length)
        {
            if (path[position] == '[')
            {
                if (!TryReadBrackets(path, ref position, out var step))
                    return false;

                result.Add(step);
                continue;
            }

            if (path[position] == '.')
            {
                position++;
                continue;
            }

            if (!TryReadName(path, ref position, out var name))
                return false;

            result.Add(new JsonPathStep(name, 0));
        }

        return true;
    }

    #endregion

    #region Tools

    private static bool TryReadBrackets(string path, ref int position, out JsonPathStep step)
    {
        step = default;
        position++;

        if (position < path.Length && path[position] is '"' or '\'')
        {
            if (!TryReadQuoted(path, ref position, out var name) || position >= path.Length || path[position] != ']')
                return false;

            position++;
            step = new JsonPathStep(name, 0);
            return true;
        }

        var end = path.IndexOf(']', position);
        if (end < 0 || !int.TryParse(path.AsSpan(position, end - position), out var index) || index < 0)
            return false;

        position = end + 1;
        step = new JsonPathStep(null, index);
        return true;
    }

    private static bool TryReadName(string path, ref int position, out string name)
    {
        if (path[position] == '"')
            return TryReadQuoted(path, ref position, out name);

        var start = position;
        while (position < path.Length && path[position] is not ('.' or '['))
            position++;

        name = path[start..position];
        return true;
    }

    private static bool TryReadQuoted(string path, ref int position, out string name)
    {
        name = string.Empty;

        var end = path.IndexOf(path[position], position + 1);
        if (end < 0)
            return false;

        name = path[(position + 1)..end];
        position = end + 1;
        return true;
    }

    #endregion
}
