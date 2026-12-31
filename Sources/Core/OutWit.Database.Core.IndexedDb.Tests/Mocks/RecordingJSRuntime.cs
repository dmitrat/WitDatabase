using Microsoft.JSInterop;

namespace OutWit.Database.Core.IndexedDb.Tests.Mocks;

/// <summary>
/// Writes down what the browser is asked for, and answers as the test says.
/// </summary>
public sealed class RecordingJSRuntime : IJSRuntime
{
    #region Fields

    private readonly Func<Task> m_answer;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a runtime.
    /// </summary>
    /// <param name="answer">What every call waits for; answers at once when omitted.</param>
    public RecordingJSRuntime(Func<Task>? answer = null)
    {
        m_answer = answer ?? (() => Task.CompletedTask);
    }

    #endregion

    #region IJSRuntime

    /// <inheritdoc/>
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
    {
        return InvokeAsync<TValue>(identifier, CancellationToken.None, args);
    }

    /// <inheritdoc/>
    public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        Calls.Add($"{identifier}({string.Join(", ", args ?? [])})");
        await m_answer();
        return default!;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Gets the calls in order, with their arguments.
    /// </summary>
    public List<string> Calls { get; } = [];

    #endregion
}
