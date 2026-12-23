#nullable disable
using System;
using System.Collections.Generic;

namespace Serene.Shared.Contract
{
    // Remembers processed ids for 10 minutes or the last 1,000, whichever ends first (message-contract 7.1),
    // so a message delivered twice is handled once. Thread-safe.
    public sealed class DuplicateFilter
    {
        public const int DefaultCapacity = 1000;
        public const long DefaultLifetimeMs = 10 * 60 * 1000;

        readonly int capacity;
        readonly long lifetimeMs;
        readonly Func<long> clock;
        readonly Dictionary<string, long> seen = new Dictionary<string, long>(StringComparer.Ordinal);
        readonly Queue<KeyValuePair<string, long>> order = new Queue<KeyValuePair<string, long>>();
        readonly object gate = new object();

        public DuplicateFilter(int capacity = DefaultCapacity, long lifetimeMs = DefaultLifetimeMs, Func<long> clock = null)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (lifetimeMs < 1) throw new ArgumentOutOfRangeException(nameof(lifetimeMs));
            this.capacity = capacity;
            this.lifetimeMs = lifetimeMs;
            this.clock = clock ?? UnixTime.NowMilliseconds;
        }

        // True the first time an id is seen; false for a repeat that is still remembered.
        public bool TryAdd(string id)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            lock (gate)
            {
                long now = clock();
                Prune(now);
                if (seen.ContainsKey(id)) return false;
                seen.Add(id, now);
                order.Enqueue(new KeyValuePair<string, long>(id, now));
                Prune(now);
                return true;
            }
        }

        public int Count
        {
            get { lock (gate) return seen.Count; }
        }

        void Prune(long now)
        {
            while (order.Count > 0 && (seen.Count > capacity || now - order.Peek().Value > lifetimeMs))
            {
                KeyValuePair<string, long> oldest = order.Dequeue();
                if (seen.TryGetValue(oldest.Key, out long at) && at == oldest.Value) seen.Remove(oldest.Key);
            }
        }
    }
}
