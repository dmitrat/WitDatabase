namespace OutWit.Database.Core.Tests.Durability.Interruption;

/// <summary>
/// One thing a database asked of a file.
/// </summary>
internal sealed record MediaOperation(MediaOperationKind Kind, bool IsJournal, long Offset = 0, byte[]? Data = null)
{
    #region Functions

    public void ApplyTo(MediaImage image)
    {
        switch (Kind)
        {
            case MediaOperationKind.Write:
                image.Write(Offset, Data!);
                break;

            case MediaOperationKind.SetLength:
                image.SetLength(Offset);
                break;
        }
    }

    public void ApplyFirstHalfTo(MediaImage image)
    {
        if (Kind == MediaOperationKind.Write)
            image.Write(Offset, Data.AsSpan(0, Data!.Length / 2));
    }

    public void ApplySectorsTo(MediaImage image, Func<bool> isWritten)
    {
        if (Kind != MediaOperationKind.Write)
        {
            if (isWritten())
                ApplyTo(image);

            return;
        }

        // The sectors of the device, not of the write.
        for (long position = Offset; position < Offset + Data!.Length;)
        {
            var next = Math.Min((position / InterruptedMedia.SECTOR + 1) * InterruptedMedia.SECTOR, Offset + Data.Length);

            if (isWritten())
                image.Write(position, Data.AsSpan((int)(position - Offset), (int)(next - position)));

            position = next;
        }
    }

    #endregion
}

internal enum MediaOperationKind
{
    Write,
    SetLength,
    Flush
}
