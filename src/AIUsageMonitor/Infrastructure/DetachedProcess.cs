using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIUsageMonitor.Infrastructure;

internal sealed record DetachedProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal static class DetachedProcess
{
    private const uint DetachedProcessFlag = 0x00000008;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint ProcThreadAttributeHandleList = 0x00020002;

    internal static async Task<DetachedProcessResult> RunAsync(
        string executable, string arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);

        var process = Start(executable, arguments, workingDirectory, input, output, error);
        using var processHandle = new SafeProcessHandle(process.ProcessHandle, ownsHandle: true);
        using var threadHandle = new SafeWaitHandle(process.ThreadHandle, ownsHandle: true);
        using var exitSignal = new ProcessExitSignal(processHandle);

        // Closing stdin makes the command non-interactive. The child owns the other pipe ends.
        input.DisposeLocalCopyOfClientHandle();
        input.Dispose();
        output.DisposeLocalCopyOfClientHandle();
        error.DisposeLocalCopyOfClientHandle();

        using var stdout = new StreamReader(output, Encoding.UTF8);
        using var stderr = new StreamReader(error, Encoding.UTF8);
        var readOutput = stdout.ReadToEndAsync(cancellationToken);
        var readError = stderr.ReadToEndAsync(cancellationToken);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(exitSignal,
            static (state, _) => ((TaskCompletionSource)state!).TrySetResult(),
            exited, Timeout.Infinite, executeOnlyOnce: true);
        var completion = Task.WhenAll(readOutput, readError, exited.Task);
        try
        {
            await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!GetExitCodeProcess(processHandle, out var exitCode))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            return new DetachedProcessResult(exitCode, await readOutput.ConfigureAwait(false), await readError.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            StopProcess(process.ProcessId);
            exited.TrySetCanceled(cancellationToken);
            // Observe any pipe error raised during teardown after WaitAsync stopped waiting.
            _ = completion.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        finally
        {
            registration.Unregister(null);
        }
    }

    private static ProcessInformation Start(string executable, string arguments, string workingDirectory,
        AnonymousPipeServerStream input, AnonymousPipeServerStream output, AnonymousPipeServerStream error)
    {
        var attributeSize = UIntPtr.Zero;
        _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeSize);
        if (attributeSize == UIntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var attributes = Marshal.AllocHGlobal(checked((int)attributeSize.ToUInt64()));
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref attributeSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var handleList = IntPtr.Zero;
            try
            {
                handleList = Marshal.AllocHGlobal(IntPtr.Size * 3);
                var stdin = input.ClientSafePipeHandle.DangerousGetHandle();
                var stdout = output.ClientSafePipeHandle.DangerousGetHandle();
                var stderr = error.ClientSafePipeHandle.DangerousGetHandle();
                Marshal.WriteIntPtr(handleList, 0, stdin);
                Marshal.WriteIntPtr(handleList, IntPtr.Size, stdout);
                Marshal.WriteIntPtr(handleList, IntPtr.Size * 2, stderr);
                if (!UpdateProcThreadAttribute(attributes, 0, (UIntPtr)ProcThreadAttributeHandleList,
                    handleList, (UIntPtr)(IntPtr.Size * 3), IntPtr.Zero, IntPtr.Zero))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                var startup = new StartupInfoEx
                {
                    StartupInfo = new StartupInfo
                    {
                        Size = (uint)Marshal.SizeOf<StartupInfoEx>(),
                        Flags = StartfUseStdHandles | StartfUseShowWindow,
                        ShowWindow = 0, // SW_HIDE
                        StandardInput = stdin,
                        StandardOutput = stdout,
                        StandardError = stderr
                    },
                    Attributes = attributes
                };
                var commandLine = new StringBuilder($"\"{executable}\" {arguments}");
                if (!CreateProcessW(executable, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                    DetachedProcessFlag | ExtendedStartupInfoPresent, IntPtr.Zero, workingDirectory, ref startup, out var process))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                return process;
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(handleList);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(attributes);
        }
    }

    private static void StopProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The process may exit while cancellation is being handled.
        }
    }

    private sealed class ProcessExitSignal : WaitHandle
    {
        internal ProcessExitSignal(SafeProcessHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal uint Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedSize;
        internal IntPtr ReservedData, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        internal StartupInfo StartupInfo;
        internal IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        internal IntPtr ProcessHandle, ThreadHandle;
        internal int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory,
        ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref UIntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, UIntPtr attribute, IntPtr value,
        UIntPtr size, IntPtr previousValue, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int exitCode);
}
