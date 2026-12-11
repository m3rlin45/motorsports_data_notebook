using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace InfernoCloud.Tests;

/// <summary>
/// Every read of a request's body, counted ahead of the whole pipeline: the body every
/// middleware and route is handed (and the reader made over it) is this one.
/// </summary>
internal sealed class BodyReads : IStartupFilter
{
    private int calls;
    private long bytes;

    public int Calls => Volatile.Read(ref calls);

    public long Bytes => Interlocked.Read(ref bytes);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(
                async (context, rest) =>
                {
                    context.Request.Body = new Counted(context.Request.Body, this);
                    await rest(context);
                }
            );
            next(app);
        };

    private sealed class Counted(Stream inner, BodyReads reads) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            Interlocked.Increment(ref reads.calls);
            Interlocked.Add(ref reads.bytes, read);
            return read;
        }
    }
}
