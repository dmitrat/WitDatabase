namespace OutWit.Database.Values;

/// <summary>
/// One step of a JSON path: into a property, or into an element of an array.
/// </summary>
/// <param name="Name">The property, or null where the step is an index.</param>
/// <param name="Index">The position in the array, counted from zero; means nothing beside a name.</param>
internal readonly record struct JsonPathStep(string? Name, int Index);
