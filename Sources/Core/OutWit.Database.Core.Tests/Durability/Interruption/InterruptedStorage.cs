using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Core.Tests.Durability.Interruption;

internal sealed class InterruptedStorage : IStorage
{
    #region Fields

    private readonly InterruptedMedia m_media;

    #endregion

    #region Constructors

    public InterruptedStorage(InterruptedMedia media, int pageSize)
    {
        m_media = media;
        PageSize = pageSize;
    }

    #endregion

    #region IStorage

    public void ReadPage(long pageNumber, Span<byte> buffer)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Page {pageNumber} of {PageCount}");

        var read = m_media.StorageImage.Read(pageNumber * PageSize, buffer[..PageSize]);
        buffer[read..PageSize].Clear();
    }

    public ValueTask ReadPageAsync(long pageNumber, Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ReadPage(pageNumber, buffer.Span);
        return ValueTask.CompletedTask;
    }

    public void WritePage(long pageNumber, ReadOnlySpan<byte> buffer)
    {
        m_media.Record(new MediaOperation(MediaOperationKind.Write, false, pageNumber * PageSize, buffer[..PageSize].ToArray()));
    }

    public ValueTask WritePageAsync(long pageNumber, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        WritePage(pageNumber, buffer.Span);
        return ValueTask.CompletedTask;
    }

    public void Flush() => m_media.Record(new MediaOperation(MediaOperationKind.Flush, false));

    public ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        Flush();
        return ValueTask.CompletedTask;
    }

    public void SetSize(long pageCount)
    {
        m_media.Record(new MediaOperation(MediaOperationKind.SetLength, false, pageCount * PageSize));
    }

    public void Dispose()
    {
    }

    public int PageSize { get; }

    public long PageCount => m_media.StorageImage.Length / PageSize;

    public bool IsReadOnly => false;

    public string ProviderKey => "file";

    #endregion
}
