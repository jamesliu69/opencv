using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace VisionPro
{
    internal sealed class ModbusLoopbackException(byte function, byte exceptionCode) : IOException($"Modbus exception: function=0x{function:X2}, code=0x{exceptionCode:X2}")
    {
        internal byte Function      { get; } = function;
        internal byte ExceptionCode { get; } = exceptionCode;
    }

    /// <summary>本機 TCP 測試客戶端。不得指定遠端地址，不會自動重送寫入。</summary>
    internal sealed class ModbusLoopbackClient
    {
        private readonly int      _port;
        private readonly TimeSpan _timeout;
        private          int      _transaction;

        internal ModbusLoopbackClient(int port, TimeSpan timeout)
        {
            if(port is < 1 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(port));
            }

            if(timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(1))
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }
            _port    = port;
            _timeout = timeout;
        }

        internal async Task<ushort[]> ReadAsync(ushort address, ushort count, CancellationToken token = default(CancellationToken))
        {
            if(count is < 1 or > 125)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            byte[] request  = Command(3, address, count);
            byte[] response = await ExchangeAsync(request, token).ConfigureAwait(false);

            if(response.Length != 2 + 2 * count || response[1] != 2 * count)
            {
                throw new InvalidDataException("Modbus 讀取回覆長度不符。");
            }
            ushort[] registers = new ushort[count];

            for(int i = 0; i < count; i++)
            {
                registers[i] = ModbusLoopbackWire.U16(response.AsSpan(2 + 2 * i));
            }
            return registers;
        }

        internal async Task WriteAsync(ushort address, ushort value, CancellationToken token = default(CancellationToken))
        {
            byte[] request = Command(6, address, value);
            byte[] reply   = await ExchangeAsync(request, token).ConfigureAwait(false);

            if(!request.AsSpan().SequenceEqual(reply))
            {
                throw new InvalidDataException("Modbus 寫入回覆不符。");
            }
        }

        internal async Task WriteMultipleAsync(ushort address, ushort[] values, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(values);

            if(values.Length is < 1 or > 123)
            {
                throw new ArgumentOutOfRangeException(nameof(values));
            }
            byte[] request = new byte[6 + 2 * values.Length];
            Command(0x10, address, (ushort)values.Length).CopyTo(request, 0);
            request[5] = (byte)(2 * values.Length);

            for(int i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6 + 2 * i), values[i]);
            }
            byte[] reply = await ExchangeAsync(request, token).ConfigureAwait(false);

            if(!request.AsSpan(0, 5).SequenceEqual(reply))
            {
                throw new InvalidDataException("Modbus 多暫存器寫入回覆不符。");
            }
        }

        internal Task TriggerAsync(ushort sequence, CancellationToken token = default(CancellationToken)) => WriteAsync(ModbusLoopbackServer.Trigger, sequence, token);

        internal Task AcknowledgeAsync(ushort sequence, CancellationToken token = default(CancellationToken)) => WriteAsync(ModbusLoopbackServer.ResultAck, sequence, token);

        private static byte[] Command(byte function, ushort address, ushort value)
        {
            byte[] pdu = new byte[5];
            pdu[0] = function;
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1), address);
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3), value);
            return pdu;
        }

        private async Task<byte[]> ExchangeAsync(byte[] request, CancellationToken token)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(_timeout);
            using TcpClient client      = new(AddressFamily.InterNetwork);
            ushort          transaction = unchecked((ushort)Interlocked.Increment(ref _transaction));

            try
            {
                await client.ConnectAsync(IPAddress.Loopback, _port, deadline.Token).ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                await ModbusLoopbackWire.WriteAsync(stream, transaction, ModbusLoopbackServer.UnitId, request, deadline.Token).ConfigureAwait(false);
                ModbusLoopbackWire.Frame response = await ModbusLoopbackWire.ReadAsync(stream, deadline.Token).ConfigureAwait(false);

                if(response.Transaction != transaction || response.Unit != ModbusLoopbackServer.UnitId)
                {
                    throw new InvalidDataException("Modbus 回覆 transaction 或 unit 不符。");
                }

                if(response.Pdu[0] == (request[0] | 0x80) && response.Pdu.Length == 2)
                {
                    throw new ModbusLoopbackException(request[0], response.Pdu[1]);
                }

                if(response.Pdu[0] != request[0])
                {
                    throw new InvalidDataException("Modbus 回覆 function 不符。");
                }
                return response.Pdu;
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                throw new TimeoutException("Modbus TCP 回覆逾時；讀取 Sequence 與狀態再決定是否重送相同序號。");
            }
        }
    }
}
