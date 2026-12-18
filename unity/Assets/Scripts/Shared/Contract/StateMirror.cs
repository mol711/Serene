#nullable disable
using System.Collections.Generic;

namespace Serene.Shared.Contract
{
    // A copy of the Unity-owned state (message-contract 5.3) kept by System Core and Agent Core.
    // A snapshot replaces everything; a change replaces only the groups it carries (the character,
    // the room, or furniture items by furnitureId). Changes numbered before the current snapshot
    // on the same connection are stale and dropped (7.1). Thread-safe; readers get a copy.
    public sealed class StateMirror
    {
        readonly object gate = new object();
        StatePayload state;
        long snapshotSeq;

        public bool HasState
        {
            get { lock (gate) return state != null; }
        }

        public void ApplySnapshot(long seq, StatePayload snapshot)
        {
            lock (gate)
            {
                state = Copy(snapshot) ?? new StatePayload();
                if (state.Furniture == null) state.Furniture = new List<FurnitureState>();
                else state.Furniture.RemoveAll(item => item == null);
                snapshotSeq = seq;
            }
        }

        // Returns false when the change is dropped: no snapshot yet on this connection, or older than it.
        public bool ApplyChange(long seq, StatePayload change)
        {
            if (change == null) return false;
            lock (gate)
            {
                if (state == null || seq < snapshotSeq) return false;
                change = Copy(change);
                if (change.Character != null) state.Character = change.Character;
                if (change.Room != null) state.Room = change.Room;
                if (change.Models != null) state.Models = change.Models;
                if (change.Furniture != null)
                {
                    foreach (FurnitureState item in change.Furniture)
                    {
                        if (item?.FurnitureId == null) continue;
                        int index = state.Furniture.FindIndex(existing => existing != null && existing.FurnitureId == item.FurnitureId);
                        if (index >= 0) state.Furniture[index] = item;
                        else state.Furniture.Add(item);
                    }
                }
                return true;
            }
        }

        // Forget everything, for example when Unity disconnects. The next snapshot starts over.
        public void Clear()
        {
            lock (gate)
            {
                state = null;
                snapshotSeq = 0;
            }
        }

        public StatePayload Read()
        {
            lock (gate) return Copy(state);
        }

        static StatePayload Copy(StatePayload value) =>
            value == null ? null : ContractJson.ToPayload(value).ToObject<StatePayload>(ContractJson.Serializer);
    }
}
