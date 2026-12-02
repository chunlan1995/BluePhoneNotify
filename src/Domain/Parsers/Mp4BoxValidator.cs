using System.Buffers.Binary;
using System.Text;

namespace PhoneNotify.Domain.Parsers;

internal static class Mp4BoxValidator
{
    public static void Validate(string path)
    {
        using var file = File.OpenRead(path);
        bool hasMoov = false;
        bool hasMdat = false;
        var header = new byte[8];

        while (file.Position + 8 <= file.Length)
        {
            file.ReadExactly(header);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string type = Encoding.ASCII.GetString(header, 4, 4);
            int headerBytes = 8;

            if (size == 1)
            {
                file.ReadExactly(header);
                ulong extended = BinaryPrimitives.ReadUInt64BigEndian(header);
                if (extended > long.MaxValue)
                {
                    throw new IOException("录屏数据大小无效");
                }

                size = (long)extended;
                headerBytes = 16;
            }
            else if (size == 0)
            {
                size = file.Length - file.Position + 8;
            }

            if (size < headerBytes || size - headerBytes > file.Length - file.Position)
            {
                throw new IOException("录屏文件未完整写入");
            }

            hasMoov |= type == "moov";
            hasMdat |= type == "mdat";
            file.Position += size - headerBytes;
        }

        if (!hasMoov || !hasMdat)
        {
            throw new IOException("录屏缺少视频数据或索引");
        }
    }
}
