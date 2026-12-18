#nullable enable
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// System Core's Pipe A listener (message-contract 3.1, 3.4).
// Uses CreateNamedPipeW with PIPE_REJECT_REMOTE_CLIENTS and current-user-only DACL (same guarantees as Pipe B).
// Each launch uses a fresh random pipe name to avoid colliding with leftover processes or sibling app instances.
[SupportedOSPlatform("windows")]
internal sealed class AgentPipeServer : IAsyncDisposable
{
    private readonly NamedPipeServerStream pipe;
    private int disposed;

    public AgentPipeServer(string? pipeName = null)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName) ? CreateRandomPipeName() : pipeName;
        pipe = CreateInstance(PipeName);
    }

    public string PipeName { get; }

    public static string CreateRandomPipeName() => $"Serene.Agent.{Guid.NewGuid():N}";

    public async Task<NamedPipeChannel> AcceptAsync(Action<string>? log = null, CancellationToken cancellationToken = default, int? expectedClientProcessId = null)
    {
        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        if (expectedClientProcessId is int expectedPid)
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint clientPid) || clientPid != (uint)expectedPid)
            {
                if (Interlocked.Exchange(ref disposed, 1) == 0)
                    await pipe.DisposeAsync().ConfigureAwait(false);
                throw new UnauthorizedAccessException($"Unexpected client PID connected to pipe '{PipeName}'.");
            }
        }
        // Transfer ownership of the connected pipe to NamedPipeChannel.
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(AgentPipeServer));
        }
        return new NamedPipeChannel(pipe, MessageSource.System, log: log);
    }

    private static NamedPipeServerStream CreateInstance(string pipeName)
    {
        const uint PipeAccessDuplex = 0x3, FileFlagOverlapped = 0x40000000, FileFlagFirstPipeInstance = 0x80000;
        const uint PipeTypeByte = 0x0, PipeReadModeByte = 0x0, PipeWait = 0x0, PipeRejectRemoteClients = 0x8;
        const int ErrorAccessDenied = 5;

        SecurityIdentifier user = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("No current user SID.");
        var descriptor = new RawSecurityDescriptor($"O:{user.Value}D:P(A;;GA;;;{user.Value})");
        byte[] binary = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(binary, 0);
        GCHandle pinned = GCHandle.Alloc(binary, GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pinned.AddrOfPinnedObject(),
                InheritHandle = 0
            };
            SafePipeHandle handle = CreateNamedPipeW(@"\\.\pipe\" + pipeName,
                PipeAccessDuplex | FileFlagOverlapped | FileFlagFirstPipeInstance,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                1, 0, 0, 0, ref attributes);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                if (error == ErrorAccessDenied)
                    throw new UnauthorizedAccessException($"Pipe '{pipeName}' is owned by another process.");
                throw new IOException($"Could not create pipe '{pipeName}' (Win32 error {error}).", error);
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            pinned.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle Pipe, out uint ClientProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes securityAttributes);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            return pipe.DisposeAsync();
        return ValueTask.CompletedTask;
    }
}
