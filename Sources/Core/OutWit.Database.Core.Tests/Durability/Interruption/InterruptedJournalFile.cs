using OutWit.Database.Core.Interfaces;

namespace OutWit.Database.Core.Tests.Durability.Interruption;

internal sealed class InterruptedJournalFile : IPageJournalFile
{
    #region Fields

    private readonly InterruptedMedia m_media;

    #endregion

    #region Constructors

    public InterruptedJournalFile(InterruptedMedia media)
    {
        m_media = media;
    }

    #endregion

    #region IPageJournalFile

    public int Read(long offset, Span<byte> buffer) => m_media.JournalImage.Read(offset, buffer);

    public void Write(long offset, ReadOnlySpan<byte> data) =>
        m_media.Record(new MediaOperation(MediaOperationKind.Write, true, offset, data.ToArray()));

    public void Flush() => m_media.Record(new MediaOperation(MediaOperationKind.Flush, true));

    public void SetLength(long length) => m_media.Record(new MediaOperation(MediaOperationKind.SetLength, true, length));

    public void Delete() => SetLength(0);

    public void Dispose()
    {
    }

    public long Length => m_media.JournalImage.Length;

    #endregion
}
