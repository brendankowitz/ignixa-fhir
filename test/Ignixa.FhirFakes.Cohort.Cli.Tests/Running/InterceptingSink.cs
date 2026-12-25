// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Sinks;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Running;

/// <summary>
/// Decorates a sink with hooks that run at precise points of a run (before a part begins, before each write to a part,
/// before and after a part commits, after a part is disposed, before a small file is written), to inject failures and
/// cancellation there. Each hook receives the run-relative path.
/// </summary>
internal sealed class InterceptingSink(IRunSink inner) : IRunSink
{
    public Action<string>? BeforeBeginPart { get; init; }

    public Action<string>? BeforeWrite { get; init; }

    public Action<string>? BeforeCommit { get; init; }

    public Action<string>? AfterCommit { get; init; }

    /// <summary>Runs after the inner part writer is disposed, so a throwing hook leaves no temp file behind.</summary>
    public Action<string>? AfterDispose { get; init; }

    /// <summary>Runs before <see cref="WriteSmallFileAsync"/> and <see cref="TryCreateSmallFileAsync"/> reach the inner sink.</summary>
    public Action<string>? BeforeWriteSmallFile { get; init; }

    public async Task<IPartWriter> BeginPartAsync(string relativePath, CancellationToken cancellationToken)
    {
        BeforeBeginPart?.Invoke(relativePath);
        return new InterceptingPartWriter(await inner.BeginPartAsync(relativePath, cancellationToken), relativePath, this);
    }

    public Task<bool> ExistsAsync(string relativePath, CancellationToken cancellationToken) => inner.ExistsAsync(relativePath, cancellationToken);

    public Task<long?> GetLengthAsync(string relativePath, CancellationToken cancellationToken) => inner.GetLengthAsync(relativePath, cancellationToken);

    public Task DeleteUncommittedAsync(string relativePrefix, CancellationToken cancellationToken) => inner.DeleteUncommittedAsync(relativePrefix, cancellationToken);

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken cancellationToken) => inner.OpenReadAsync(relativePath, cancellationToken);

    public Task<IReadOnlyList<string>> ListAsync(string relativePrefix, CancellationToken cancellationToken) => inner.ListAsync(relativePrefix, cancellationToken);

    public Task DeleteAsync(string relativePath, CancellationToken cancellationToken) => inner.DeleteAsync(relativePath, cancellationToken);

    public Task WriteSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        BeforeWriteSmallFile?.Invoke(relativePath);
        return inner.WriteSmallFileAsync(relativePath, content, cancellationToken);
    }

    public Task<bool> TryCreateSmallFileAsync(string relativePath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        BeforeWriteSmallFile?.Invoke(relativePath);
        return inner.TryCreateSmallFileAsync(relativePath, content, cancellationToken);
    }

    public Task<byte[]> ReadSmallFileAsync(string relativePath, CancellationToken cancellationToken) =>
        inner.ReadSmallFileAsync(relativePath, cancellationToken);

    private sealed class InterceptingPartWriter(IPartWriter inner, string path, InterceptingSink hooks) : IPartWriter
    {
        public Stream Stream { get; } = new InterceptingStream(inner.Stream, () => hooks.BeforeWrite?.Invoke(path));

        public async Task<PartCommit> CommitAsync(CancellationToken cancellationToken)
        {
            hooks.BeforeCommit?.Invoke(path);
            PartCommit commit = await inner.CommitAsync(cancellationToken);
            hooks.AfterCommit?.Invoke(path);
            return commit;
        }

        public async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            hooks.AfterDispose?.Invoke(path);
        }
    }

    /// <summary>Forwards every write to the part's stream after running a hook; disposing it disposes the part's stream.</summary>
    private sealed class InterceptingStream(Stream inner, Action beforeWrite) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            beforeWrite();
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            beforeWrite();
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
