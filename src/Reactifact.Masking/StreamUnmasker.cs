namespace Reactifact.Masking;

/// <summary>Incremental placeholder restorer that holds back trailing partial tokens.</summary>
public sealed class StreamUnmasker
{
    private readonly MaskVault _vault;
    private readonly int _maxHold;
    private string _buffer = "";

    /// <summary>Creates a stream unmasker over a per-request vault.</summary>
    /// <param name="vault">Vault with placeholders issued for the request.</param>
    /// <param name="maxHold">Maximum trailing characters held while partial (default 256).</param>
    public StreamUnmasker(MaskVault vault, int maxHold = 256)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _maxHold = Math.Max(0, maxHold);
    }

    /// <summary>Feeds a chunk and returns the restored safe prefix.</summary>
    public string Feed(string? text)
    {
        if (string.IsNullOrEmpty(text) && _buffer.Length == 0)
        {
            return "";
        }
        var buffer = _buffer + (text ?? "");
        var cut = SafeCut(buffer);
        _buffer = buffer[cut..];
        var restored = _vault.RestoreText(buffer[..cut]);
        _vault.UnknownPlaceholders += restored.Unknown;
        _vault.RepairedPlaceholders += restored.Repaired;
        return restored.Text;
    }

    /// <summary>Flushes any held trailing text.</summary>
    public string Flush()
    {
        if (_buffer.Length == 0)
        {
            return "";
        }
        var restored = _vault.RestoreText(_buffer);
        _buffer = "";
        _vault.UnknownPlaceholders += restored.Unknown;
        _vault.RepairedPlaceholders += restored.Repaired;
        return restored.Text;
    }

    private int SafeCut(string buffer)
    {
        var start = buffer.LastIndexOf("[[", StringComparison.Ordinal);
        if (start != -1 && !buffer[start..].Contains("]]", StringComparison.Ordinal))
        {
            return buffer.Length - start <= _maxHold ? start : buffer.Length;
        }
        start = buffer.LastIndexOf('[');
        if (start != -1 && !buffer[start..].Contains(']'))
        {
            return buffer.Length - start <= _maxHold ? start : buffer.Length;
        }
        return buffer.Length;
    }
}
