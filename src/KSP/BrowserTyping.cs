using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace KerbalNews.KSP
{
    /// <summary>
    /// Keeps the keyboard away from the game while the player is typing in the browser: Space must not stage the
    /// rocket, and neither may any other key fly, warp or switch craft.
    ///
    /// The lock follows the text box's own focus, read fresh every frame, so it cannot outlive the typing: it goes when
    /// the box loses focus, and when the window is closed, shrunk, switched off or destroyed.
    ///
    /// Sending a message used to drop the focus (the page is rebuilt), so the next sentence typed went to the game and
    /// its first Space staged the rocket. The box that sent the message now takes the focus back, and the lock is held
    /// across the gap.
    /// </summary>
    public partial class Browser
    {
        /// <summary>Everything the keyboard can do to the game. Mouse-only things (part menus, manoeuvre nodes, the
        /// toolbar) are left alone.</summary>
        const ControlTypes TypeLockMask = ControlTypes.KEYBOARDINPUT | ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.STAGING
            | ControlTypes.THROTTLE | ControlTypes.THROTTLE_CUT_MAX | ControlTypes.WHEEL_STEER | ControlTypes.WHEEL_THROTTLE | ControlTypes.LINEAR
            | ControlTypes.GROUPS_ALL | ControlTypes.CUSTOM_ACTION_GROUPS | ControlTypes.EVA_INPUT | ControlTypes.VESSEL_SWITCHING
            | ControlTypes.TIMEWARP | ControlTypes.MAP | ControlTypes.MAP_TOGGLE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.PAUSE
            | ControlTypes.CAMERACONTROLS | ControlTypes.CAMERAMODES | ControlTypes.MISC | ControlTypes.EDITOR_SOFT_LOCK;

        /// <summary>The lock stays this long after the focus goes, so a key already on its way down does not reach the game.</summary>
        const float TypeGrace = 0.4f;
        /// <summary>A box counts as "just typed in" for this long: a click on Send takes the focus first and acts after.</summary>
        const float SendWindow = 1.5f;

        /// <summary>Every text box on the page, named or not (two boxes can share a name, and only one is in <see cref="fields"/>).</summary>
        readonly List<TMP_InputField> pageFields = new List<TMP_InputField>();
        float typingSeen = -100f;
        bool typingShown;
        string lastFieldName, lastFieldUrl, lastFieldText = "";
        float lastFieldSeen = -100f;
        bool submitting;
        string refocusName, refocusUrl;
        TMP_InputField refocusField;
        int refocusWait;
        float refocusUntil;

        /// <summary>True while the game's keys are switched off for typing.</summary>
        public bool TypingLockHeld { get { return InputLockManager.GetControlLock(TypeLock) != ControlTypes.None; } }

        TMP_InputField FocusedField()
        {
            foreach (var f in pageFields) if (f != null && f.isFocused) return f;
            foreach (var f in chromeFields) if (f != null && f.isFocused) return f;
            return null;
        }

        string NameOf(TMP_InputField f)
        {
            foreach (var kv in fields) if (kv.Value == f) return kv.Key;
            return null;
        }

        /// <summary>First thing every frame, before anything that could fail: is a text box focused, and the lock to match.</summary>
        bool TypingUpdate()
        {
            float now = Time.realtimeSinceStartup;
            Refocus(now);
            var f = FocusedField();
            bool typing = f != null;
            if (typing)
            {
                typingSeen = now;
                string name = NameOf(f);
                if (name != null) { lastFieldName = name; lastFieldUrl = url; lastFieldSeen = now; lastFieldText = f.text ?? ""; }
                else lastFieldName = null;
            }
            bool hold = typing || now - typingSeen < TypeGrace || refocusName != null;
            // Set again every frame while it is wanted: the game clears every lock at a scene change.
            if (hold) InputLockManager.SetControlLock(TypeLockMask, TypeLock);
            else InputLockManager.RemoveControlLock(TypeLock);
            if (hold != typingShown) { typingShown = hold; nextStatus = 0; }
            return typing;
        }

        /// <summary>Gives the keyboard back to the game at once: the window was closed, shrunk, switched off or destroyed.</summary>
        void ReleaseTyping()
        {
            typingSeen = -100f;
            lastFieldName = null;
            refocusName = null; refocusField = null;
            typingShown = false;
            InputLockManager.RemoveControlLock(TypeLock);
        }

        void OnDisable() { ReleaseTyping(); InputLockManager.RemoveControlLock(HoverLock); InputLockManager.RemoveControlLock(SelectLock); }

        /// <summary>Called as an action starts: which box, if any, was being typed in a moment ago on this page.</summary>
        string SendingField()
        {
            if (lastFieldName == null || lastFieldUrl != url) return null;
            return Time.realtimeSinceStartup - lastFieldSeen < SendWindow ? lastFieldName : null;
        }

        /// <summary>Called when the action is done. Enter always keeps the box; a clicked button keeps it only when the box
        /// came back empty (a message was sent), so saving a form does not pull the keyboard back.</summary>
        void RefocusAfterAction(string name, string urlBefore, bool byEnter)
        {
            if (name == null || url != urlBefore) return;
            TMP_InputField f;
            if (!fields.TryGetValue(name, out f) || f == null) return;
            bool sent = lastFieldText.Trim() != "" && (f.text ?? "") == "";
            if (!byEnter && !sent) return;
            refocusName = name; refocusUrl = url; refocusField = null;
            refocusWait = 1;   // not in the frame of the key press: the new box would see the same Enter
            refocusUntil = Time.realtimeSinceStartup + 1f;
        }

        void Refocus(float now)
        {
            if (refocusName == null) return;
            if (now > refocusUntil || url != refocusUrl) { refocusName = null; refocusField = null; return; }
            if (refocusWait > 0) { refocusWait--; return; }
            if (refocusField == null)
            {
                TMP_InputField f;
                if (!fields.TryGetValue(refocusName, out f) || f == null || !f.gameObject.activeSelf) { refocusName = null; return; }
                refocusField = f;
                f.onFocusSelectAll = false;   // carry on typing after the text, not over it
                f.ActivateInputField();
                return;
            }
            if (refocusField.isFocused)
            {
                refocusField.caretPosition = (refocusField.text ?? "").Length;
                refocusName = null; refocusField = null;
            }
        }

        // ------------------------------------------------------------------ self-test

        /// <summary>Self-test: puts the caret in a named box, as a click would.</summary>
        public bool FocusFieldForTest(string name)
        {
            TMP_InputField f;
            if (!fields.TryGetValue(name, out f) || f == null) return false;
            f.gameObject.SetActive(true);
            f.ActivateInputField();
            return true;
        }

        public bool FieldFocused(string name) { TMP_InputField f; return fields.TryGetValue(name, out f) && f != null && f.isFocused; }

        /// <summary>Self-test: types into a named box and presses Enter in it.</summary>
        public bool SubmitForTest(string name, string text)
        {
            TMP_InputField f;
            if (!fields.TryGetValue(name, out f) || f == null) return false;
            f.text = text;
            lastFieldText = text;
            f.onSubmit.Invoke(text);
            return true;
        }

        /// <summary>Self-test: shrinks the window to its small widget, or brings it back.</summary>
        public void MinimizeForTest(bool mini) { if (mini) Minimize(); else Restore(); }

        /// <summary>Self-test: takes the caret out of whatever box has it, as a click elsewhere would.</summary>
        public void BlurForTest() { var f = FocusedField(); if (f != null) f.DeactivateInputField(); }
    }
}
