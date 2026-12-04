#nullable disable
using System;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using Serene.Diagnostics;
using UnityEditor;
using UnityEngine;

// Unity (Mono) client of the duplex pipe probe (message-contract 3.6). Run it with tools/Test-PipeDuplex.ps1,
// which starts the .NET server first. Batch mode only:
//   Unity.exe -batchmode -nographics -projectPath unity -executeMethod PipeDuplexProbeRunner.Run -probePipe <name>
public static class PipeDuplexProbeRunner
{
    static readonly (string Mode, PipeOptions Options)[] Modes =
    {
        ("async", PipeOptions.Asynchronous),
        ("async_current_user_only", PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly),
        // Expected to deadlock on Windows: a handle opened without overlapped I/O serializes its reads and writes.
        ("blocking", PipeOptions.None),
    };

    public static void Run()
    {
        string pipeName = Argument("-probePipe");
        var report = new PipeDuplexProbe.Report();
        Debug.Log($"PIPE_PROBE_RUNTIME unity={Application.unityVersion} framework={RuntimeInformation.FrameworkDescription} " +
            $"clr={Environment.Version} os={RuntimeInformation.OSDescription}");
        try
        {
            if (string.IsNullOrEmpty(pipeName)) throw new ArgumentException("Pass -probePipe <name>.");
            foreach (var (mode, options) in Modes)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options))
                    {
                        client.Connect(10000);
                        bool blocking = (options & PipeOptions.Asynchronous) == 0;
                        PipeDuplexProbe.RunClient(client, blocking, mode, report).GetAwaiter().GetResult();
                    }
                }
                catch (Exception ex)
                {
                    report.Add(mode, "connect", false, clock.ElapsedMilliseconds, ex.GetType().Name + ": " + ex.Message);
                }
                // Give the server time to drop the connection and listen again.
                Thread.Sleep(500);
            }

            using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                client.Connect(10000);
                PipeDuplexProbe.SendQuit(client, false).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            report.Add("runner", "setup", false, 0, ex.GetType().Name + ": " + ex.Message);
        }

        foreach (string line in report.Lines) Debug.Log(line);
        Debug.Log("PIPE_PROBE_DONE");
        EditorApplication.Exit(0);
    }

    static string Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
