using System.Buffers.Binary;

namespace VisionPro
{
    /// <summary>Modbus TCP ADU: 7-byte MBAP header, big endian, protocol ID 0, bounded PDU.</summary>
    internal static class ModbusLoopbackWire
    {
        internal static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);

        internal static async Task<Frame> ReadAsync(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[7];
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            ushort length = U16(header.AsSpan(4));

            if(U16(header.AsSpan(2)) != 0 || length is < 2 or > 254)
            {
                throw new InvalidDataException("無效的 Modbus MBAP header。");
            }
            byte[] pdu = new byte[length - 1];
            await stream.ReadExactlyAsync(pdu, token).ConfigureAwait(false);
            return new Frame(U16(header), header[6], pdu);
        }

        internal static async Task WriteAsync(Stream stream, ushort transaction, byte unit, byte[] pdu, CancellationToken token)
        {
            if(pdu.Length is < 1 or > 253)
            {
                throw new ArgumentException("無效的 Modbus PDU。");
            }
            byte[] frame = new byte[7 + pdu.Length];
            BinaryPrimitives.WriteUInt16BigEndian(frame,           transaction);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(pdu.Length + 1));
            frame[6] = unit;
            pdu.CopyTo(frame, 7);
            await stream.WriteAsync(frame, token).ConfigureAwait(false);
        }

        internal sealed record Frame(ushort Transaction, byte Unit, byte[] Pdu);
    }
}
