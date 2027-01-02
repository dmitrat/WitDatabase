using OutWit.Common.Abstract;
using OutWit.Common.Aspects;
using OutWit.Common.Values;

namespace OutWit.Database.Studio.Models;

/// <summary>
/// Information about a database connection.
/// </summary>
public sealed class ConnectionInfo : ModelBase
{
    #region Constants

    private const string DEFAULT_STORAGE_ENGINE = "btree";
    public const string DEFAULT_ENCRYPTION = "aes-gcm";
    public const string CHACHA20 = "chacha20-poly1305";

    /// <summary>"No colour chosen" - the manager gives out the next one in its rotation.</summary>
    public const int NO_COLOUR = -1;

    #endregion

    #region Functions

    public void Reset()
    {
        FilePath = string.Empty;
        IsEncrypted = false;
        Password = null;
        IsReadOnly = false;
        IsLegacyEncryption = false;
        MayRewriteOldIndexes = false;
        StorageEngine = DEFAULT_STORAGE_ENGINE;
        EncryptionProvider = DEFAULT_ENCRYPTION;
        DisplayName = null;
        ColorIndex = NO_COLOUR;
    }

    #endregion

    #region Model Base

    public override bool Is(ModelBase modelBase, double tolerance = 1E-07)
    {
        if (modelBase is not ConnectionInfo other)
            return false;

        return FilePath.Is(other.FilePath)
            && IsEncrypted.Is(other.IsEncrypted)
            && Password.Is(other.Password)
            && IsReadOnly.Is(other.IsReadOnly)
            && IsLegacyEncryption.Is(other.IsLegacyEncryption)
            && MayRewriteOldIndexes.Is(other.MayRewriteOldIndexes)
            && StorageEngine.Is(other.StorageEngine)
            && EncryptionProvider.Is(other.EncryptionProvider)
            && ColorIndex.Is(other.ColorIndex)
            && DisplayName.Is(other.DisplayName);
    }

    public override ConnectionInfo Clone()
    {
        return new ConnectionInfo
        {
            FilePath = FilePath,
            IsEncrypted = IsEncrypted,
            Password = Password,
            IsReadOnly = IsReadOnly,
            IsLegacyEncryption = IsLegacyEncryption,
            MayRewriteOldIndexes = MayRewriteOldIndexes,
            StorageEngine = StorageEngine,
            EncryptionProvider = EncryptionProvider,
            ColorIndex = ColorIndex,
            DisplayName = DisplayName
        };
    }

    #endregion

    #region Functions

    /// <summary>
    /// Builds the connection string from this connection info. Carries the password, so it belongs to
    /// the engine and nowhere else - never to a log, a message, a history entry or a saved list. Use
    /// <see cref="ToLogString"/> for anything a human or a file will see.
    /// </summary>
    public string BuildConnectionString()
    {
        return Build(redactSecrets: false);
    }

    /// <summary>
    /// The same connection string with the password replaced. Everything that makes a failed open
    /// diagnosable - the data source, read-only, whether encryption was asked for, the store - is kept:
    /// a log that says nothing about the attempt is a different defect from one that says too much.
    /// An encryption asked for WITHOUT a password is written too, and said to be without one: the engine
    /// is not told of it at all, so this line is the only place where it can be seen.
    /// </summary>
    public string ToLogString()
    {
        return Build(redactSecrets: true);
    }

    private string Build(bool redactSecrets)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
            throw new InvalidOperationException("FilePath must be specified before building connection string.");

        var builder = new System.Text.StringBuilder();
        builder.Append($"Data Source={FilePath}");

        if (IsReadOnly)
            builder.Append(";Mode=ReadOnly");

        if (IsEncrypted && !string.IsNullOrEmpty(Password))
        {
            // The algorithm used to be written as a constant "aes-gcm", which meant a database created
            // with ChaCha20-Poly1305 could not be opened by Studio at all - the provider was handed the
            // wrong key and answered that the password was wrong.
            builder.Append($";Encryption={EncryptionProvider}");
            builder.Append(redactSecrets ? ";Password=***" : $";Password={Password}");

            // Only ever beside a password: it selects the OLD scheme for a database that has one, and
            // means nothing for a database that is not encrypted.
            if (IsLegacyEncryption)
                builder.Append(";Legacy Encryption=true");
        }
        else if (IsEncrypted && redactSecrets)
        {
            builder.Append($";Encryption={EncryptionProvider} (no password)");
        }

        if (!string.IsNullOrEmpty(StorageEngine) && StorageEngine != DEFAULT_STORAGE_ENGINE)
            builder.Append($";Store={StorageEngine}");

        return builder.ToString();
    }

    public override string ToString()
    {
        return FilePath ?? "(no database)";
    }

    #endregion

    #region Properties

    /// <summary>
    /// Gets or sets the database file path.
    /// </summary>
    [Notify]
    public string FilePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the database is encrypted.
    /// </summary>
    [Notify]
    public bool IsEncrypted { get; set; }

    /// <summary>
    /// Gets or sets the encryption password (if encrypted).
    /// </summary>
    [Notify]
    public string? Password { get; set; }

    /// <summary>
    /// The encryption provider key - <c>aes-gcm</c> or <c>chacha20-poly1305</c>.
    ///
    /// <para>
    /// It exists because it was a constant. Studio wrote <c>Encryption=aes-gcm</c> into every
    /// connection string, so a ChaCha20 database - which the engine creates perfectly well - could not
    /// be opened by Studio at all, and the failure looked like a wrong password.
    /// </para>
    /// <para>
    /// It cannot be DETECTED for an existing database: the header naming the provider is inside the
    /// encrypted page. It is a choice at creation and a remembered property of a saved connection.
    /// </para>
    /// </summary>
    [Notify]
    public string EncryptionProvider { get; set; } = DEFAULT_ENCRYPTION;

    /// <summary>
    /// Gets or sets whether to open the database in read-only mode.
    /// </summary>
    [Notify]
    public bool IsReadOnly { get; set; }

    /// <summary>
    /// Opens a database written under the encryption scheme that preceded the crypto preamble.
    /// </summary>
    /// <remarks>
    /// Since engine 14.0.0 such a database is refused unless this is asked for, because its salt is
    /// derived from its password and stored in the clear and its nonce counter restarts on every
    /// open. Studio offers it after the refusal rather than in advance: the point of ticking it is to
    /// get the data out, and the way to stop needing it is to change the database's password, which
    /// rewrites the file in the current format.
    /// </remarks>
    [Notify]
    public bool IsLegacyEncryption { get; set; }

    /// <summary>
    /// Whether opening the database may write its old indexes anew, after which engine 15.1.0 and before
    /// cannot open it. Set when the person has said so, and never stored with a saved connection.
    /// </summary>
    [Notify]
    public bool MayRewriteOldIndexes { get; set; }

    /// <summary>
    /// Gets or sets the storage engine (btree, lsm).
    /// </summary>
    [Notify]
    public string StorageEngine { get; set; } = DEFAULT_STORAGE_ENGINE;

    /// <summary>
    /// Gets or sets the display name for this connection.
    /// </summary>
    [Notify]
    public string? DisplayName { get; set; }

    /// <summary>
    /// The colour that marks this connection's tabs (WS-3, WS-46), or <see cref="NO_COLOUR"/> to let
    /// the manager pick the next one.
    ///
    /// <para>
    /// It is chosen in the Open dialog because the colour is what tells a person where a query is
    /// about to go, and "wherever the manager happened to be in its rotation" is not a property anyone
    /// can remember. A connection reopened from the saved list keeps the colour it was given.
    /// </para>
    /// </summary>
    [Notify]
    public int ColorIndex { get; set; } = NO_COLOUR;

    #endregion
}
