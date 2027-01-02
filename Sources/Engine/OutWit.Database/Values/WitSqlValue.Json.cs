using OutWit.Database.Types;
using System.Text.Json;

namespace OutWit.Database.Values
{
    public readonly partial struct WitSqlValue
    {
        #region Json Operations

        /// <summary>
        /// Extracts a value from JSON using a JSON path.
        /// </summary>
        /// <param name="path">JSON path (e.g., "$.name" or "name").</param>
        /// <returns>The extracted value, or NULL if not found.</returns>
        public WitSqlValue JsonExtract(string path)
        {
            if (m_type != WitSqlType.Json || m_objectValue is null)
                return Null;

            var element = m_objectValue switch
            {
                JsonDocument doc => doc.RootElement,
                JsonElement elem => elem,
                _ => default
            };

            return ExtractFromElement(element, path);
        }

        /// <summary>
        /// Gets the type of JSON value.
        /// </summary>
        /// <returns>JSON type name: "null", "boolean", "number", "string", "array", "object".</returns>
        public string JsonType()
        {
            if (m_type != WitSqlType.Json)
                return "null";

            var element = m_objectValue switch
            {
                JsonDocument doc => doc.RootElement,
                JsonElement elem => elem,
                _ => default
            };

            return element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => "null",
                JsonValueKind.True or JsonValueKind.False => "boolean",
                JsonValueKind.Number => "number",
                JsonValueKind.String => "string",
                JsonValueKind.Array => "array",
                JsonValueKind.Object => "object",
                _ => "null"
            };
        }

        /// <summary>
        /// Gets the length of a JSON array.
        /// </summary>
        /// <returns>Array length, or NULL if not an array.</returns>
        public WitSqlValue JsonArrayLength()
        {
            if (m_type != WitSqlType.Json)
                return Null;

            var element = m_objectValue switch
            {
                JsonDocument doc => doc.RootElement,
                JsonElement elem => elem,
                _ => default
            };

            return element.ValueKind == JsonValueKind.Array
                ? FromInt(element.GetArrayLength())
                : Null;
        }

        #endregion

        #region Json Tools

        private string JsonToString()
        {
            return m_objectValue switch
            {
                JsonDocument doc => doc.RootElement.GetRawText(),
                JsonElement elem => elem.GetRawText(),
                _ => string.Empty
            };
        }

        private static WitSqlValue ExtractFromElement(JsonElement element, string path)
        {
            if (!JsonPath.TryParse(path, out var steps))
                return Null;

            var current = element;

            foreach (var step in steps)
            {
                if (step.Name != null)
                {
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(step.Name, out current))
                        return Null;
                }
                else
                {
                    if (current.ValueKind != JsonValueKind.Array || step.Index >= current.GetArrayLength())
                        return Null;

                    current = current[step.Index];
                }
            }

            return JsonElementToSqlValue(current);
        }

        private static WitSqlValue JsonElementToSqlValue(JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => Null,
                JsonValueKind.True => True,
                JsonValueKind.False => False,
                JsonValueKind.Number when element.TryGetInt64(out var l) => FromInt(l),
                JsonValueKind.Number => FromReal(element.GetDouble()),
                JsonValueKind.String => FromText(element.GetString()!),
                JsonValueKind.Array or JsonValueKind.Object => FromJson(element),
                _ => Null
            };
        }

        #endregion
    }
}
