namespace OutWit.Database.Core.Tests.Durability.Interruption;

/// <summary>
/// The content of a file.
/// </summary>
internal sealed class MediaImage
{
    #region Fields

    private byte[] m_data = [];

    #endregion

    #region Functions

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset >= Length)
            return 0;

        var count = (int)Math.Min(buffer.Length, Length - offset);
        m_data.AsSpan((int)offset, count).CopyTo(buffer);
        return count;
    }

    public void Write(long offset, ReadOnlySpan<byte> data)
    {
        if (offset + data.Length > Length)
            SetLength(offset + data.Length);

        data.CopyTo(m_data.AsSpan((int)offset));
    }

    public void SetLength(long length)
    {
        if (length > m_data.Length)
            Array.Resize(ref m_data, (int)Math.Max(length, m_data.Length * 2));
        else if (length < Length)
            m_data.AsSpan((int)length, (int)(Length - length)).Clear();

        Length = length;
    }

    public byte[] ToArray() => m_data.AsSpan(0, (int)Length).ToArray();

    public MediaImage Clone() => new() { m_data = m_data.AsSpan(0, (int)Length).ToArray(), Length = Length };

    #endregion

    #region Properties

    public long Length { get; private set; }

    #endregion
}
