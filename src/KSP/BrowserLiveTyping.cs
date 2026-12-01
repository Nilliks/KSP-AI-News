using System.Linq;
using TMPro;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Lets a page redraw itself while the player's caret is in one of its text boxes. A chat box keeps the keyboard
    /// after a message is sent, and the page used to wait for the caret to leave before it redrew, so the answer only
    /// appeared once the player clicked somewhere else. Now the page redraws when something really arrived, and if the
    /// box had to be rebuilt, the new box gets the caret back with the text and caret place it had.
    /// </summary>
    public partial class Browser
    {
        /// <summary>Something really arrived (an answer, a story, a click's result), as opposed to a page's own clock.</summary>
        bool arrived;
        string liveName; int liveCaret; int liveWait; float liveUntil; TMP_InputField liveField;

        /// <summary>The named page box with the caret in it, or null (no box, an unnamed one, or the address bar).</summary>
        string FocusedPageField()
        {
            foreach (var kv in fields) if (kv.Value != null && kv.Value.isFocused) return kv.Key;
            return null;
        }

        /// <summary>Whether a redraw can be done without losing what the player is typing.</summary>
        bool CanRedrawWhileTyping()
        {
            if (FocusedPageField() != null) return true;
            // The address bar is not part of the page, so the page can change under it. An unnamed page box cannot be found again.
            return chromeFields.Any(f => f != null && f.isFocused) && !unnamedFields.Any(f => f != null && f.isFocused);
        }

        /// <summary>A page refreshing itself, keeping the caret where it is.</summary>
        void SoftRenderKeepingCaret()
        {
            string name = FocusedPageField();
            TMP_InputField before = null;
            int caret = 0;
            if (name != null) { before = fields[name]; caret = before.caretPosition; }
            Render(true, false, true, true);
            if (name == null) return;
            TMP_InputField after;
            if (fields.TryGetValue(name, out after) && after == before && after != null) return;   // patched in place, the box was never touched
            liveName = name; liveCaret = caret; liveField = null;
            liveWait = 1;   // the new box is not ready in the frame it is made
            liveUntil = Time.realtimeSinceStartup + 1f;
        }

        /// <summary>Hands the caret back to a box that was rebuilt under it. Called first thing every frame.</summary>
        void LiveRefocus()
        {
            if (liveName == null) return;
            if (Time.realtimeSinceStartup > liveUntil) { liveName = null; liveField = null; return; }
            if (liveWait > 0) { liveWait--; return; }
            if (liveField == null)
            {
                TMP_InputField f;
                if (!fields.TryGetValue(liveName, out f) || f == null || !f.gameObject.activeSelf) { liveName = null; return; }
                liveField = f;
                f.onFocusSelectAll = false;   // carry on typing, not over what is there
                f.ActivateInputField();
                return;
            }
            if (liveField.isFocused)
            {
                int n = (liveField.text ?? "").Length;
                liveField.caretPosition = Mathf.Clamp(liveCaret, 0, n);
                liveName = null; liveField = null;
            }
        }
    }
}
