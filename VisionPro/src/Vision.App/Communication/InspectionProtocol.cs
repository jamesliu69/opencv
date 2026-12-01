using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace VisionPro
{
    internal sealed record InspectionProtocolRequest(int Version, string Command, Guid RequestId, string Serial, string Lot, Guid RecipeId, int RecipeVersion, string Filename)
    {
        internal static InspectionProtocolRequest Status()     => new(1, "Status", Guid.Empty, "", "", Guid.Empty, 0, "");
        internal static InspectionProtocolRequest Ack(Guid id) => new(1, "ResultAck", id, "", "", Guid.Empty, 0, "");

        internal static InspectionProtocolRequest Inspect(Guid id, string serial, string lot, Guid recipeId, int recipeVersion, string filename) => new(1, "Inspect", id, serial, lot, recipeId, recipeVersion, filename);
    }

    internal sealed record InspectionProtocolResult(Guid RecordId, InspectionStatus Status,    string Detail);
    internal sealed record InspectionProtocolReply(int   Version,  Guid             RequestId, string State, InspectionProtocolResult? Result, string? Error, bool Acknowledged);

    /// <summary>Version 1: one UTF-8 JSON line per request and response; reconnect for every exchange.</summary>
    internal static class InspectionProtocol
    {
        internal const          int          MaxMessageBytes = 8192;
        internal const          int          Version         = 1;
        private static readonly UTF8Encoding Utf8            = new(false, true);

        internal static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token) where T : class
        {
            byte[] buffer = new byte[MaxMessageBytes + 1];
            int    length = 0;

            while(length < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);

                if(read == 0)
                {
                    throw new InvalidDataException("訊息缺少換行結尾。");
                }
                int end = Array.IndexOf(buffer, (byte)'\n', length, read);

                if(end >= 0)
                {
                    if(end != length + read - 1)
                    {
                        throw new InvalidDataException("每次連線僅接受一筆訊息。");
                    }
                    int    count = end > 0 && buffer[end - 1] == '\r' ? end - 1 : end;
                    string json  = Utf8.GetString(buffer, 0, count);
                    return JsonSerializer.Deserialize<T>(json, VisionJson.Options) ?? throw new InvalidDataException("JSON 訊息不可為空。");
                }
                length += read;
            }
            throw new InvalidDataException("訊息超過 8192 bytes。");
        }

        internal static async Task WriteAsync<T>(Stream stream, T message, CancellationToken token)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, VisionJson.Options);

            if(data.Length > MaxMessageBytes)
            {
                throw new InvalidDataException("訊息超過 8192 bytes。");
            }
            await stream.WriteAsync(data,                 token).ConfigureAwait(false);
            await stream.WriteAsync(new[] { (byte)'\n' }, token).ConfigureAwait(false);
        }

        internal static string LimitDetail(string? detail) => string.IsNullOrEmpty(detail) ? "" : detail.Length > 512 ? detail[..512] : detail;
    }

    /// <summary>Offline client simulator; remote addresses cannot be supplied.</summary>
    internal sealed class LoopbackInspectionClient
    {
        private readonly int      _port;
        private readonly TimeSpan _timeout;

        internal LoopbackInspectionClient(int port, TimeSpan timeout)
        {
            if(port is < 1 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(port));
            }

            if(timeout <= TimeSpan.Zero || timeout > TimeSpan.FromHours(2))
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }
            _port    = port;
            _timeout = timeout;
        }

        internal async Task<InspectionProtocolReply> ExchangeAsync(InspectionProtocolRequest request, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(request);
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(_timeout);
            using TcpClient client = new(AddressFamily.InterNetwork);

            try
            {
                await client.ConnectAsync(IPAddress.Loopback, _port, deadline.Token).ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                await InspectionProtocol.WriteAsync(stream, request, deadline.Token).ConfigureAwait(false);
                InspectionProtocolReply reply = await InspectionProtocol.ReadAsync<InspectionProtocolReply>(stream, deadline.Token).ConfigureAwait(false);

                if(reply.Version != InspectionProtocol.Version || reply.RequestId != request.RequestId || reply.State is not ("Ready" or "Busy" or "Done" or "Error"))
                {
                    throw new InvalidDataException("回覆協定版本、請求識別或狀態不符。");
                }
                return reply;
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                throw new TimeoutException("TCP 回覆逾時；請使用相同 RequestId 查詢或重試。");
            }
        }
    }
}
