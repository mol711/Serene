#nullable disable
namespace Serene.Mascot
{
    // What Serene is told about the cursor on the mascot (room.mascotHover and room.mascotDragging, contract
    // version 1.8; ticket F2-4). Hover turns on at once; off only after the cursor has been off the character for a
    // moment, so the edges of the silhouette and the gaps between the arms and the body do not send a message every
    // frame. While the mouse button is held it counts as off; once the press becomes a drag, dragging turns on at
    // once so that Serene hides its icons right away (they would not keep up with the moving character).
    // No Unity types, so the desktop tests check it.
    public sealed class MascotHoverReport
    {
        public const double OffDelaySeconds = 0.25;

        private bool reported;
        private bool reportedDragging;
        private bool waitingOff;
        private double offSince;

        public bool Reported => reported;
        public bool Dragging => reportedDragging;

        // Returns true when the reported hover or dragging changed.
        public bool Update(bool hovering, bool pressing, bool dragging, double now)
        {
            bool draggingChanged = dragging != reportedDragging;
            reportedDragging = dragging;
            return UpdateHover(hovering, pressing, now) | draggingChanged;
        }

        private bool UpdateHover(bool hovering, bool pressing, double now)
        {
            if (pressing || hovering)
            {
                waitingOff = false;
                bool next = !pressing;
                if (next == reported) return false;
                reported = next;
                return true;
            }
            if (!reported) return false;
            if (!waitingOff)
            {
                waitingOff = true;
                offSince = now;
                return false;
            }
            if (now - offSince < OffDelaySeconds) return false;
            waitingOff = false;
            reported = false;
            return true;
        }
    }
}
