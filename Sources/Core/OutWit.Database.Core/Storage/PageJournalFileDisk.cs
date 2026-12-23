using Microsoft.Win32.SafeHandles;
using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Core.Storage;

/// <summary>
/// A page journal in a file. The file is created by the first write and removed when the database is
/// closed, so its presence after a restart means that the last session was interrupted.
/// </summary>
public sealed class PageJournalFileDisk : IPageJournalFile
{
    #region Fields

    private readonly string m_path;

    private readonly bool m_isReadOnly;

    private SafeFileHandle? m_handle;

    private bool m_disposed;

    #endregion

    #region Constructors

    /// <summary>
    /// Opens the journal at a path when it is there. Creates nothing.
    /// </summary>
    /// <param name="path">Path of the journal file.</param>
    /// <param name="readOnly">Whether the journal may only be read.</param>
    public PageJournalFileDisk(string path, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        m_path = path;
        m_isReadOnly = readOnly;

        if (File.Exists(path))
            m_handle = Open(FileMode.Open);
    }

    #endregion

    #region Functions

    /// <inheritdoc/>
    public int Read(long offset, Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (m_handle == null)
            return 0;

        var total = 0;

        while (total < buffer.Length)
        {
            var read = RandomAccess.Read(m_handle, buffer[total..], offset + total);
            if (read == 0)
                break;

            total += read;
        }

        return total;
    }

    /// <inheritdoc/>
    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        m_handle ??= Open(FileMode.OpenOrCreate);

        RandomAccess.Write(m_handle, data, offset);
    }

    /// <inheritdoc/>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (m_handle != null)
            RandomAccess.FlushToDisk(m_handle);
    }

    /// <inheritdoc/>
    public void SetLength(long length)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (m_handle != null)
            RandomAccess.SetLength(m_handle, length);
    }

    /// <inheritdoc/>
    public void Delete()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);

        if (m_handle == null)
            return;

        m_handle.Dispose();
        m_handle = null;

        File.Delete(m_path);
    }

    #endregion

    #region Tools

    private SafeFileHandle Open(FileMode mode)
    {
        return File.OpenHandle(
            m_path,
            mode,
            m_isReadOnly ? FileAccess.Read : FileAccess.ReadWrite,
            m_isReadOnly ? FileShare.Read : FileShare.None,
            FileOptions.RandomAccess);
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
            return;

        m_disposed = true;

        m_handle?.Dispose();
        m_handle = null;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public long Length => m_handle == null ? 0 : RandomAccess.GetLength(m_handle);

    #endregion
}
