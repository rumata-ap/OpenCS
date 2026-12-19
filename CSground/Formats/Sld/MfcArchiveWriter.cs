using System.Text;

namespace CSground.Formats.Sld;

/// <summary>Бинарный писатель примитивов сериализации MFC CArchive.</summary>
public sealed class MfcArchiveWriter : IDisposable
{
    static MfcArchiveWriter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private readonly BinaryWriter _writer;
    private readonly Stream _stream;

    public MfcArchiveWriter(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
    }

    public long Position
    {
        get => _stream.Position;
        set => _stream.Position = value;
    }

    public long Length => _stream.Length;

    public void WriteByte(byte value) => _writer.Write(value);
    public void WriteInt16(short value) => _writer.Write(value);
    public void WriteUInt16(ushort value) => _writer.Write(value);
    public void WriteInt32(int value) => _writer.Write(value);
    public void WriteUInt32(uint value) => _writer.Write(value);
    public void WriteSingle(float value) => _writer.Write(value);
    public void WriteDouble(double value) => _writer.Write(value);
    public void WriteBytes(byte[] buffer) => _writer.Write(buffer);

    /// <summary>Записывает строку MFC CString в кодировке UTF-16LE (с поддержкой длины &gt;= 255 символов).</summary>
    public void WriteCString(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _writer.Write((byte)0);
            return;
        }

        _writer.Write((byte)0xFF);
        _writer.Write((byte)0xFE);
        _writer.Write((byte)0xFF);

        int charCount = value.Length;
        if (charCount < 0xFF)
        {
            _writer.Write((byte)charCount);
        }
        else
        {
            _writer.Write((byte)0xFF);
            _writer.Write((ushort)charCount);
        }

        _writer.Write(Encoding.Unicode.GetBytes(value));
    }

    public void Flush() => _writer.Flush();

    public void Dispose() => _writer.Dispose();
}
