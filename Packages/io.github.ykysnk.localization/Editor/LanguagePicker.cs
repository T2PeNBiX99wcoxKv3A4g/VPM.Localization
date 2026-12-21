using System;
using System.Linq;
using JetBrains.Annotations;
using UnityEngine.UIElements;

namespace io.github.ykysnk.Localization.Editor
{
    /// <summary>
    ///     Ready-made language picker for UI Toolkit: it lists every language of one localization id and switches the
    ///     selected one on change, which updates every element that was localized through <c>UILocalize</c>.
    ///     <para>
    ///         A plain <see cref="VisualElement" />, so it can be dropped into any tree and styled through the
    ///         <c>language-picker</c> class. Create one with <see cref="LocalizationHelper.CreateLanguagePicker" />;
    ///         for a fully custom control, read <see cref="LocalizationHelper.Languages" /> and call
    ///         <see cref="LocalizationHelper.SetLanguage" /> instead.
    ///     </para>
    /// </summary>
    [PublicAPI]
    public class LanguagePicker : VisualElement
    {
        private readonly string _localizationID;
        private readonly bool _autoLanguage;
        private UpdateHelper? _autoLabelRegistration;
        private UpdateHelper? _labelRegistration;
        private string[] _languageIds = Array.Empty<string>();
        private PopupField<int>? _popup;
        private GlobalLocalization.LocalizationUpdated? _reloadHandler;

        /// <summary>Creates the picker for one localization id. Prefer <see cref="LocalizationHelper.CreateLanguagePicker" />.</summary>
        /// <param name="localizationID">Localization id of the assets to list.</param>
        /// <param name="autoLanguage">
        ///     Whether to start the list with the <strong>Auto</strong> entry. When <c>false</c> the entry is omitted and
        ///     a stored Auto selection is shown as the language currently in effect.
        /// </param>
        public LanguagePicker(string localizationID, bool autoLanguage = true)
        {
            _localizationID = localizationID;
            _autoLanguage = autoLanguage;
            AddToClassList("language-picker");

            // The language assets are loaded on a delay; build now when they are already there.
            GlobalLocalization.EnsureLoaded();
            Rebuild();

            _reloadHandler = Rebuild;
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                GlobalLocalization.OnLocalizationReload += _reloadHandler;
                GlobalLocalization.OnLocalizationChanged += OnLanguageChanged;
                Rebuild();
            });
            RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                GlobalLocalization.OnLocalizationReload -= _reloadHandler;
                GlobalLocalization.OnLocalizationChanged -= OnLanguageChanged;
                _labelRegistration?.Dispose();
                _labelRegistration = null;
                _autoLabelRegistration?.Dispose();
                _autoLabelRegistration = null;
            });
        }

        /// <summary>Language id that is selected now, for example <c>ja-JP</c>.</summary>
        public string SelectedLanguage
        {
            get => GlobalLocalization.GetSelectedLanguage(_localizationID);
            set => GlobalLocalization.SetSelectedLanguage(_localizationID, value);
        }

        /// <summary>
        ///     Rebuilds the popup. An element that was created before the delayed first load gets its entries here,
        ///     through <see cref="GlobalLocalization.OnLocalizationReload" />.
        /// </summary>
        private void Rebuild()
        {
            if (!GlobalLocalization.TryGetLanguageLists(_localizationID, out var ids, out var names) || ids.Length == 0)
                return;

            _languageIds = ids;
            _labelRegistration?.Dispose();
            _labelRegistration = null;
            _autoLabelRegistration?.Dispose();
            _autoLabelRegistration = null;
            Clear();

            var stored = GlobalLocalization.GetSelectedLanguage(_localizationID);
            int selectedIndex;
            if (_autoLanguage)
            {
                selectedIndex = stored == GlobalLocalization.AutoLanguage
                    ? 0
                    : Array.IndexOf(ids, stored) + 1;
                if (stored != GlobalLocalization.AutoLanguage && selectedIndex == 0)
                {
                    // The pref points at a language that was renamed or removed; fall back to auto.
                    selectedIndex = 0;
                    GlobalLocalization.SetSelectedLanguage(_localizationID, GlobalLocalization.AutoLanguage);
                }
            }
            else
            {
                // Without the Auto entry, show the language that is currently in effect. An explicit language that
                // was renamed or removed falls back to the default language and repairs the pref.
                var shown = stored == GlobalLocalization.AutoLanguage
                    ? GlobalLocalization.GetEffectiveLanguage(_localizationID)
                    : stored;
                selectedIndex = Array.IndexOf(ids, shown);
                if (selectedIndex < 0)
                {
                    selectedIndex = GlobalLocalization.GetDefaultLanguageIndex(ids);
                    GlobalLocalization.SetSelectedLanguage(_localizationID, ids[selectedIndex]);
                }
            }

            // The Auto entry, when present, is at index 0; the languages follow in display order.
            var offset = _autoLanguage ? 1 : 0;
            var choices = Enumerable.Range(0, ids.Length + offset).ToList();

            string NameAt(int index) => _autoLanguage && index == 0
                ? Text(GlobalLocalization.LanguageAutoLabelKey)
                : names[index - offset];

            var popup = new PopupField<int>(Text(GlobalLocalization.LanguageLabelKey), choices, selectedIndex,
                NameAt, NameAt)
            {
                tooltip = Text(GlobalLocalization.LanguageLabelKey + GlobalLocalization.TooltipExt)
            };

            popup.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue < 0 || evt.newValue >= _languageIds.Length + offset) return;
                GlobalLocalization.SetSelectedLanguage(_localizationID,
                    _autoLanguage && evt.newValue == 0
                        ? GlobalLocalization.AutoLanguage
                        : _languageIds[evt.newValue - offset]);
            });

            _labelRegistration = UpdateHelper.Register(_localizationID, GlobalLocalization.LanguageLabelKey,
                (label, tooltip) =>
                {
                    popup.label = label;
                    popup.tooltip = tooltip;
                }, this);

            if (_autoLanguage)
                _autoLabelRegistration = UpdateHelper.Register(_localizationID, GlobalLocalization.LanguageAutoLabelKey,
                    (_, _) => RefreshSelection(), this);

            _popup = popup;
            Add(popup);
        }

        /// <summary>Keeps the control in sync when the language is switched from somewhere else.</summary>
        private void OnLanguageChanged(string localizationID, string language)
        {
            if (localizationID != _localizationID) return;
            RefreshSelection();
        }

        /// <summary>
        ///     Points the popup at the stored selection and rewrites its displayed text, so the auto entry also follows
        ///     a language or asset change.
        /// </summary>
        private void RefreshSelection()
        {
            if (_popup == null) return;

            var stored = GlobalLocalization.GetSelectedLanguage(_localizationID);
            int index;
            if (_autoLanguage)
            {
                index = stored == GlobalLocalization.AutoLanguage ? 0 : Array.IndexOf(_languageIds, stored) + 1;
                if (index < 0) index = 0;
            }
            else
            {
                var shown = stored == GlobalLocalization.AutoLanguage
                    ? GlobalLocalization.GetEffectiveLanguage(_localizationID)
                    : stored;
                index = Array.IndexOf(_languageIds, shown);
                if (index < 0) index = 0;
            }

            _popup.SetValueWithoutNotify(index);
        }

        private string Text(string key) => GlobalLocalization.S(_localizationID, key);
    }
}