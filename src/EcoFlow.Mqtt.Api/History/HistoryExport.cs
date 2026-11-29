using EcoFlow.Mqtt.Api.History.Blocks;

using Microsoft.AspNetCore.Http;

using System.Buffers;
using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Text;

namespace EcoFlow.Mqtt.Api.History;

// The whole kept history as one Export message, see history.proto. Blocks are sent as they are stored, still compressed,
// so nothing is decoded and the response is about as big as the memory the history uses.
internal sealed class HistoryExport(ImmutableArray<HistoryField> fields, ImmutableArray<HistoryBlock> blocks) : IResult
{
    private const int BlockField = 2;
    private const int FieldField = 1;

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.ContentType = "application/x-protobuf";
        httpContext.Response.Headers.ContentDisposition = "attachment; filename=\"history.pb\"";

        await WriteAsync(httpContext.Response.BodyWriter, httpContext.RequestAborted).ConfigureAwait(continueOnCapturedContext: false);
    }

    public async Task WriteAsync(PipeWriter pipeWriter, CancellationToken cancellationToken = default)
    {
        ArrayBufferWriter<byte> message = new();

        foreach (HistoryField field in fields)
        {
            message.ResetWrittenCount();
            HistoryCodec.WriteField(message, field: 1, Encoding.UTF8.GetBytes(field.SerialNumber));
            HistoryCodec.WriteField(message, field: 2, Encoding.UTF8.GetBytes(field.Path));
            HistoryCodec.WriteField(pipeWriter, FieldField, message.WrittenSpan);
        }

        foreach (HistoryBlock block in blocks)
        {
            // The open block is the only one not compressed yet.
            HistoryBlock compressed = block.Compress();

            message.ResetWrittenCount();
            HistoryCodec.WriteField(message, field: 1, ulong.CreateChecked(compressed.StartTime));
            HistoryCodec.WriteField(message, field: 2, ulong.CreateChecked(compressed.EndTime));
            HistoryCodec.WriteField(message, field: 3, ulong.CreateChecked(compressed.KeyframeCount));

            // The counts and the size a reader needs before it takes the data apart.
            HistoryCodec.WriteField(message, field: 4, ulong.CreateChecked(compressed.ChangeCount));
            HistoryCodec.WriteField(message, field: 5, ulong.CreateChecked(compressed.UncompressedLength));
            HistoryCodec.WriteField(message, field: 6, compressed.Data.Span);
            HistoryCodec.WriteField(pipeWriter, BlockField, message.WrittenSpan);

            FlushResult flushResult = await pipeWriter.FlushAsync(cancellationToken)
                .ConfigureAwait(continueOnCapturedContext: false);

            // Nobody is reading anymore.
            if (flushResult.IsCompleted)
                return;
        }
    }
}
