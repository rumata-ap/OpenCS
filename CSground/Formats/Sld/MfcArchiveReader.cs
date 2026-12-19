using System.Text;

namespace CSground.Formats.Sld;

/// <summary>Бинарный читатель примитивов сериализации MFC CArchive (включая CString ANSI Windows-1251 и UTF-16LE).</summary>
public sealed class MfcArchiveReader : IDisposable
{
    static MfcArchiveReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private readonly BinaryReader _reader;
    private readonly Stream _stream;

    public MfcArchiveReader(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
    }

    public long Position
    {
        get => _stream.Position;
        set => _stream.Position = value;
    }

    public long Length => _stream.Length;

    public byte ReadByte() => _reader.ReadByte();
    public short ReadInt16() => _reader.ReadInt16();
    public ushort ReadUInt16() => _reader.ReadUInt16();
    public int ReadInt32() => _reader.ReadInt32();
    public uint ReadUInt32() => _reader.ReadUInt32();
    public long ReadInt64() => _reader.ReadInt64();
    public ulong ReadUInt64() => _reader.ReadUInt64();
    public float ReadSingle() => _reader.ReadSingle();
    public double ReadDouble() => _reader.ReadDouble();
    public byte[] ReadBytes(int count) => _reader.ReadBytes(count);

    /// <summary>Читает строку MFC CString (ANSI Windows-1251 или Unicode UTF-16LE).</summary>
    public string ReadCString()
    {
        byte b = _reader.ReadByte();
        if (b == 0)
            return string.Empty;

        if (b != 0xFF)
        {
            byte[] rawChars = _reader.ReadBytes(b);
            return Encoding.GetEncoding(1251).GetString(rawChars);
        }

        byte flag = _reader.ReadByte();
        if (flag == 0xFE)
        {
            // Индикатор Unicode UTF-16LE (0xFF, 0xFE, 0xFF, <len>).
            // В стандартном MFC: 0xFF 0xFE 0xFF <byte len>, при len == 0xFF идёт ushort.
            byte markerOrLen = _reader.ReadByte();
            int charCount;
            if (markerOrLen == 0xFF)
            {
                byte lenByte = _reader.ReadByte();
                charCount = lenByte == 0xFF ? _reader.ReadUInt16() : lenByte;
            }
            else
            {
                charCount = markerOrLen;
            }

            if (charCount <= 0)
                return string.Empty;

            byte[] rawChars = _reader.ReadBytes(charCount * 2);
            return Encoding.Unicode.GetString(rawChars);
        }

        // ANSI-строка с 16-битной длиной
        int byteCount = flag | (_reader.ReadByte() << 8);
        if (byteCount <= 0)
            return string.Empty;

        byte[] ansiChars = _reader.ReadBytes(byteCount);
        return Encoding.GetEncoding(1251).GetString(ansiChars);
    }

    public void Dispose() => _reader.Dispose();
}
