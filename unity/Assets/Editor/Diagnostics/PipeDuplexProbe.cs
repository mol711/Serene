#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Diagnostics
{
    // message-contract 3.6: can one named pipe be read and written at the same time from Unity (Mono)?
    // The same code runs in the .NET 10 server (tests/PipeProbe, the System Core side) and in the Unity
    // Editor client (PipeDuplexProbeRunner), so both ends exchange real contract envelopes and framing.
    //
    // Phases, each with a timeout. A phase that cannot run both directions at once deadlocks and times out.
    //   1 write-while-read-pending: the client starts a read, then writes 50 messages. The server answers
    //     only after it has received all 50, so the writes must complete while the read is still waiting.
    //   2 full-duplex burst: both ends send 2,000 messages of 1-4 KB while reading the other's 2,000.
    //     The pipe buffer is far smaller, so neither side can finish unless reads and writes overlap.
    //   3 large: both ends send 3 messages of about 900 KB at the same time.
    public static class PipeDuplexProbe
    {
        public const string StartType = "probe.start";
        public const string DataType = "probe.data";
        public const string QuitType = "probe.quit";
        public static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);

        public sealed class Report
        {
            public readonly List<string> Lines = new List<string>();
            public bool Passed = true;

            public void Add(string mode, string phase, bool passed, long milliseconds, string detail = null)
            {
                Passed &= passed;
                Lines.Add($"PIPE_PROBE_RESULT mode={mode} phase={phase} result={(passed ? "PASS" : "FAIL")} ms={milliseconds}" +
                    (detail == null ? "" : " detail=" + detail.Replace('\r', ' ').Replace('\n', ' ')));
            }
        }

        static readonly Phase[] Phases =
        {
            new Phase("1-write-while-read-pending", 50, 1, i => 64),
            new Phase("2-full-duplex-burst", 2000, 2000, i => 1000 + (i * 7919) % 3000),
            new Phase("3-large-900KB", 3, 3, i => 900_000),
        };

        sealed class Phase
        {
            public Phase(string name, int clientSends, int serverSends, Func<int, int> length)
            {
                Name = name;
                ClientSends = clientSends;
                ServerSends = serverSends;
                Length = length;
            }

            public string Name { get; }
            public int ClientSends { get; }
            public int ServerSends { get; }
            public Func<int, int> Length { get; }
        }

        // Asynchronous: overlapped I/O with ReadAsync/WriteAsync. Blocking: Read and Write on two threads.
        sealed class Peer
        {
            readonly Stream stream;
            readonly bool blocking;
            readonly string source;
            long seq;

            public Peer(Stream stream, bool blocking, string source)
            {
                this.stream = stream;
                this.blocking = blocking;
                this.source = source;
            }

            public Envelope Create(string type, JObject payload) =>
                Envelope.Create(MessageKind.Event, type, source, Interlocked.Increment(ref seq), payload);

            public Task SendMany(int count, Func<int, Envelope> make)
            {
                if (blocking)
                    return Task.Factory.StartNew(() =>
                    {
                        for (int i = 0; i < count; i++) MessageFraming.Write(stream, ContractJson.Encode(make(i)));
                    }, TaskCreationOptions.LongRunning);
                return Task.Run(async () =>
                {
                    for (int i = 0; i < count; i++)
                        await MessageFraming.WriteAsync(stream, ContractJson.Encode(make(i))).ConfigureAwait(false);
                });
            }

            public Task ReceiveMany(int count, Action<int, Envelope> check)
            {
                if (blocking)
                    return Task.Factory.StartNew(() =>
                    {
                        for (int i = 0; i < count; i++) check(i, Decode(MessageFraming.Read(stream)));
                    }, TaskCreationOptions.LongRunning);
                return Task.Run(async () =>
                {
                    for (int i = 0; i < count; i++)
                        check(i, Decode(await MessageFraming.ReadAsync(stream).ConfigureAwait(false)));
                });
            }

            public async Task<Envelope> ReceiveOne()
            {
                Envelope received = null;
                await ReceiveMany(1, (i, e) => received = e).ConfigureAwait(false);
                return received;
            }

            public Task SendOne(Envelope envelope) => SendMany(1, i => envelope);

            static Envelope Decode(byte[] body)
            {
                if (body == null) throw new EndOfStreamException("The other end closed the pipe.");
                return ContractJson.Decode(body);
            }
        }

        static Envelope Data(Peer peer, Phase phase, int index)
        {
            var payload = new JObject
            {
                ["phase"] = phase.Name,
                ["index"] = index,
                ["text"] = Text(index, phase.Length(index))
            };
            return peer.Create(DataType, payload);
        }

        static string Text(int index, int length) => new string((char)('a' + index % 26), length);

        static Action<int, Envelope> Expect(Phase phase)
        {
            return (i, envelope) =>
            {
                if (envelope.Type != DataType) throw new InvalidDataException($"Expected {DataType}, got {envelope.Type}.");
                JObject p = envelope.Payload;
                if ((string)p["phase"] != phase.Name || (int)p["index"] != i || (string)p["text"] != Text(i, phase.Length(i)))
                    throw new InvalidDataException($"Message {i} of {phase.Name} arrived out of order or changed.");
            };
        }

        // Client (Unity): sends probe.start, then runs the phases.
        public static async Task RunClient(Stream stream, bool blocking, string mode, Report report)
        {
            var peer = new Peer(stream, blocking, MessageSource.Unity);
            await WithTimeout(peer.SendOne(peer.Create(StartType, new JObject { ["mode"] = mode })), "start").ConfigureAwait(false);

            foreach (Phase phase in Phases)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    Task receive = peer.ReceiveMany(phase.ServerSends, Expect(phase));
                    if (phase == Phases[0])
                    {
                        // Let the read reach the pipe before writing.
                        await Task.Delay(300).ConfigureAwait(false);
                        if (receive.IsCompleted) throw new InvalidOperationException("The read finished before the server replied.");
                    }
                    Task send = peer.SendMany(phase.ClientSends, i => Data(peer, phase, i));
                    await WithTimeout(Task.WhenAll(send, receive), phase.Name).ConfigureAwait(false);
                    report.Add(mode, phase.Name, true, clock.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    report.Add(mode, phase.Name, false, clock.ElapsedMilliseconds, ex.GetType().Name + ": " + ex.Message);
                    return;
                }
            }
        }

        // Server (.NET System Core side): the probe.start message has already been read.
        public static async Task RunServer(Stream stream, string mode, Report report)
        {
            var peer = new Peer(stream, false, MessageSource.System);
            foreach (Phase phase in Phases)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    if (phase == Phases[0])
                    {
                        // Reply only after every client message has arrived (see the class comment).
                        await WithTimeout(peer.ReceiveMany(phase.ClientSends, Expect(phase)), phase.Name).ConfigureAwait(false);
                        await WithTimeout(peer.SendMany(phase.ServerSends, i => Data(peer, phase, i)), phase.Name).ConfigureAwait(false);
                    }
                    else
                    {
                        Task send = peer.SendMany(phase.ServerSends, i => Data(peer, phase, i));
                        Task receive = peer.ReceiveMany(phase.ClientSends, Expect(phase));
                        await WithTimeout(Task.WhenAll(send, receive), phase.Name).ConfigureAwait(false);
                    }
                    report.Add(mode, phase.Name, true, clock.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    report.Add(mode, phase.Name, false, clock.ElapsedMilliseconds, ex.GetType().Name + ": " + ex.Message);
                    return;
                }
            }
        }

        public static async Task<Envelope> ReadFirst(Stream stream)
        {
            var peer = new Peer(stream, false, MessageSource.System);
            Task<Envelope> first = peer.ReceiveOne();
            await WithTimeout(first, "start").ConfigureAwait(false);
            return first.Result;
        }

        public static Task SendQuit(Stream stream, bool blocking)
        {
            var peer = new Peer(stream, blocking, MessageSource.Unity);
            return WithTimeout(peer.SendOne(peer.Create(QuitType, new JObject())), "quit");
        }

        static async Task WithTimeout(Task task, string what)
        {
            Task finished = await Task.WhenAny(task, Task.Delay(PhaseTimeout)).ConfigureAwait(false);
            if (finished != task)
            {
                // Observe the abandoned task's eventual fault so it is not reported as unobserved.
                _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                throw new TimeoutException($"{what} did not finish within {PhaseTimeout.TotalSeconds:0} s.");
            }
            await task.ConfigureAwait(false);
        }
    }
}
