using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using UnityEditor;
using UnityEngine.UIElements;

namespace io.github.ykysnk.Localization.Editor
{
    /// <summary>
    ///     Keeps one label/tooltip pair up to date when the localization is reloaded or the language changes.
    ///     Every registration is independent, so several elements can share the same key, and
    ///     <see cref="Dispose" /> removes it again when the element goes away.
    /// </summary>
    [PublicAPI]
    public class UpdateHelper : IDisposable
    {
        /// <summary>Receives the new label and tooltip of the registered key.</summary>
        public delegate void Callback(string newLabel, string newTooltip);

        // How long an owned element may stay without a panel before its registration is dropped. Trees that are
        // built and attached do so within the same frame; the grace only keeps a reparent from counting as gone.
        private const double OwnerGraceSeconds = 1.0;

        // The sweep is cheap but there is no reason to run it on every editor tick.
        private const double SweepIntervalSeconds = 0.5;

        private static readonly Dictionary<string, List<UpdateHelper>> UpdateHelpers = new();
        private static readonly List<Owned> OwnedHelpers = new();
        private static bool _sweeping;
        private static double _lastSweep;

        private readonly Callback _callback;
        private readonly string _localizeKey;
        private bool _disposed;

        private UpdateHelper(string localizationID, string localizeKey, Callback callback)
        {
            LocalizationID = localizationID;
            _localizeKey = localizeKey;
            _callback = callback;
            GlobalLocalization.RegisterHelper(this);
        }

        /// <summary>Localization group this registration belongs to.</summary>
        internal string LocalizationID { get; }

        private string FullKey => $"{LocalizationID}.{_localizeKey}";

        /// <summary>Stops updating the callback. Call this when the element it updates is removed.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            GlobalLocalization.UnregisterHelper(this);

            if (!UpdateHelpers.TryGetValue(FullKey, out var helpers)) return;

            helpers.Remove(this);
            if (helpers.Count == 0)
                UpdateHelpers.Remove(FullKey);
        }

        /// <summary>Re-reads the label and tooltip. Called by the loader when the data or language changes.</summary>
        internal void Refresh() =>
            _callback(GlobalLocalization.S(LocalizationID, _localizeKey),
                GlobalLocalization.S(LocalizationID, _localizeKey + GlobalLocalization.TooltipExt, ""));

        /// <summary>Registers a callback for one localization key.</summary>
        /// <param name="localizationID">Localization group the key belongs to.</param>
        /// <param name="localizeKey">Key whose label and <c>:tooltip</c> entry are reported.</param>
        /// <param name="callback">Invoked with the label and tooltip whenever the data or language changes.</param>
        /// <param name="owner">
        ///     Element the callback belongs to. When given, a registration whose element never reaches a panel
        ///     (an inspector window that stays hidden, a tree that is built and thrown away) is dropped on its own.
        /// </param>
        /// <returns>A handle that unregisters the callback when disposed.</returns>
        public static UpdateHelper Register(string localizationID, string localizeKey, Callback callback,
            VisualElement? owner = null)
        {
            var helper = new UpdateHelper(localizationID, localizeKey, callback);

            if (!UpdateHelpers.TryGetValue(helper.FullKey, out var helpers))
            {
                helpers = new();
                UpdateHelpers.Add(helper.FullKey, helpers);
            }

            helpers.Add(helper);
            if (owner != null) Track(helper, owner);
            return helper;
        }

        /// <summary>Registers the key that a label property would use, derived from its type and field name.</summary>
        /// <param name="localizationID">Localization group the key belongs to.</param>
        /// <param name="property">Property whose type and field name build the key.</param>
        /// <param name="callback">Invoked with the label and tooltip whenever the data or language changes.</param>
        /// <param name="owner">Element the callback belongs to; see <see cref="Register(string, string, Callback, VisualElement)" />.</param>
        public static UpdateHelper Register(string localizationID, SerializedProperty property, Callback callback,
            VisualElement? owner = null) =>
            Register(localizationID,
                $"label.{GlobalLocalization.NameToLocalizationName(property.serializedObject.targetObject.GetType().Name)}.{GlobalLocalization.NameToLocalizationName(property.name)}",
                callback, owner);

        /// <summary>Whether <see cref="Dispose" /> already removed this registration.</summary>
        internal bool IsDisposed => _disposed;

        /// <summary>
        ///     Registers a callback for a key of the localization the calling assembly declares with
        ///     <see cref="LocalizationPackageAttribute" />, so callers do not have to carry a helper around.
        /// </summary>
        /// <param name="localizeKey">Key whose label and <c>:tooltip</c> entry are reported.</param>
        /// <param name="callback">Invoked with the label and tooltip whenever the data or language changes.</param>
        /// <param name="owner">Element the callback belongs to; see <see cref="Register(string, string, Callback, VisualElement)" />.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static UpdateHelper Register(string localizeKey, Callback callback, VisualElement? owner = null) =>
            LocalizationHelper.For(Assembly.GetCallingAssembly()).UpdateRegister(localizeKey, callback, owner);

        /// <summary>
        ///     Same as <see cref="Register(string, Callback, VisualElement)" /> for the key derived from
        ///     <paramref name="property" />, resolved through the localization its target type's assembly declares.
        /// </summary>
        /// <param name="property">Property whose type and field name build the key.</param>
        /// <param name="callback">Invoked with the label and tooltip whenever the data or language changes.</param>
        /// <param name="owner">Element the callback belongs to.</param>
        public static UpdateHelper Register(SerializedProperty property, Callback callback,
            VisualElement? owner = null) =>
            LocalizationHelper.For(property.serializedObject.targetObject.GetType())
                .UpdateRegister(property, callback, owner);

        /// <summary>
        ///     Registers the callback and applies it right away, so the element shows the current text without the
        ///     caller reading it once more. The localization comes from the calling assembly, as in
        ///     <see cref="Register(string, Callback, VisualElement)" />.
        /// </summary>
        /// <param name="localizeKey">Key whose label and <c>:tooltip</c> entry are reported.</param>
        /// <param name="callback">Invoked with the label and tooltip now and whenever they change.</param>
        /// <param name="owner">Element the callback belongs to.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static UpdateHelper Bind(string localizeKey, Callback callback, VisualElement? owner = null)
        {
            var helper = LocalizationHelper.For(Assembly.GetCallingAssembly())
                .UpdateRegister(localizeKey, callback, owner);
            helper.Refresh();
            return helper;
        }

        /// <summary>
        ///     Same as <see cref="Bind(string, Callback, VisualElement)" /> for the key derived from
        ///     <paramref name="property" />.
        /// </summary>
        /// <param name="property">Property whose type and field name build the key.</param>
        /// <param name="callback">Invoked with the label and tooltip now and whenever they change.</param>
        /// <param name="owner">Element the callback belongs to.</param>
        public static UpdateHelper Bind(SerializedProperty property, Callback callback,
            VisualElement? owner = null)
        {
            var helper = LocalizationHelper.For(property.serializedObject.targetObject.GetType())
                .UpdateRegister(property, callback, owner);
            helper.Refresh();
            return helper;
        }

        private static void Track(UpdateHelper helper, VisualElement owner)
        {
            OwnedHelpers.Add(new Owned(new WeakReference<VisualElement>(owner), helper,
                EditorApplication.timeSinceStartup));
            if (_sweeping) return;

            _sweeping = true;
            _lastSweep = 0;
            EditorApplication.update += SweepOwned;
        }

        /// <summary>
        ///     Drops the registrations of elements that are gone. An inspector that is rebuilt tears its panel down
        ///     without sending DetachFromPanelEvent, and a tree that is built but never shown has no panel at all, so
        ///     waiting for that event alone leaves one registration behind per element for the rest of the session.
        ///     An element still in a panel keeps its registration.
        /// </summary>
        private static void SweepOwned()
        {
            var now = EditorApplication.timeSinceStartup;
            if (now - _lastSweep < SweepIntervalSeconds) return;
            _lastSweep = now;

            var live = 0;

            for (var i = OwnedHelpers.Count - 1; i >= 0; i--)
            {
                var owned = OwnedHelpers[i];

                if (owned.Helper.IsDisposed)
                {
                    OwnedHelpers.RemoveAt(i);
                    continue;
                }

                owned.Owner.TryGetTarget(out var owner);
                if (owner == null)
                {
                    owned.Helper.Dispose();
                    OwnedHelpers.RemoveAt(i);
                    continue;
                }

                if (owner.panel != null)
                {
                    owned.WasAttached = true;
                    live++;
                    continue;
                }

                if (!owned.WasAttached && now - owned.CreatedAt < OwnerGraceSeconds)
                {
                    live++;
                    continue;
                }

                owned.Helper.Dispose();
                OwnedHelpers.RemoveAt(i);
            }

            if (live > 0) return;

            EditorApplication.update -= SweepOwned;
            _sweeping = false;
        }

        private sealed class Owned
        {
            internal readonly double CreatedAt;
            internal readonly UpdateHelper Helper;
            internal readonly WeakReference<VisualElement> Owner;
            internal bool WasAttached;

            internal Owned(WeakReference<VisualElement> owner, UpdateHelper helper, double createdAt)
            {
                Owner = owner;
                Helper = helper;
                CreatedAt = createdAt;
            }
        }
    }
}