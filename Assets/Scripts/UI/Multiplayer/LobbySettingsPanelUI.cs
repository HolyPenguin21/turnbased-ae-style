using System;
using Game.Net;
using Game.Terrain;
using TMPro;
using UnityEngine;

namespace Game.UI
{
    // The room's match settings (S08): map size, biome, turn timer, visibility, password, slots. The host edits them
    // (each change reports the whole settings and the password); for everyone else they are read-only. Options are the
    // lobby creation dialog's (LobbyCreateDialogUI), map/biome come from MapOptionsDropdowns.
    public sealed class LobbySettingsPanelUI : MonoBehaviour
    {
        [SerializeField] private TMP_Dropdown mapSizeDropdown, biomeDropdown, timerDropdown, visibilityDropdown, slotsDropdown;
        [SerializeField] private TMP_InputField passwordField;

        private LobbySettings shown;
        private string password;
        private Action<LobbySettings, string> onChanged;

        private void Awake()
        {
            if (passwordField != null) passwordField.onEndEdit.AddListener(OnPasswordEdited);
        }

        // editable: the host. password: the host's current one (null for clients and without a password).
        public void Show(LobbySettings settings, string currentPassword, bool editable, Action<LobbySettings, string> changed)
        {
            if (settings == null) return;
            shown = settings.Clone();
            password = currentPassword;
            onChanged = editable ? changed : null;

            MapOptionsDropdowns.Populate(mapSizeDropdown, biomeDropdown, (MapSize)shown.MapSize, (Biome)shown.Biome,
                size => Report(s => s.MapSize = (int)size), biome => Report(s => s.Biome = (int)biome));
            Fill(timerDropdown, Array.ConvertAll(LobbyCreateDialogUI.TimerSeconds, LobbyBrowserRowUI.TimerLabel),
                Math.Max(0, Array.IndexOf(LobbyCreateDialogUI.TimerSeconds, shown.TimerSeconds)),
                i => Report(s => s.TimerSeconds = LobbyCreateDialogUI.TimerSeconds[i]));
            Fill(visibilityDropdown, LobbyCreateDialogUI.VisibilityLabels,
                Math.Max(0, Array.IndexOf(LobbyCreateDialogUI.VisibilityValues, shown.Visibility)),
                i => Report(s => s.Visibility = LobbyCreateDialogUI.VisibilityValues[i]));
            Fill(slotsDropdown, LobbyCreateDialogUI.Labels(LobbyCreateDialogUI.SlotValues).ToArray(),
                Math.Max(0, Array.IndexOf(LobbyCreateDialogUI.SlotValues, shown.MaxSlots)),
                i => Report(s => s.MaxSlots = LobbyCreateDialogUI.SlotValues[i]));
            foreach (TMP_Dropdown d in new[] { mapSizeDropdown, biomeDropdown, timerDropdown, visibilityDropdown, slotsDropdown })
                if (d != null) d.interactable = editable;

            if (passwordField != null)
            {
                // Clients never see the password; Invite only has none (as in the creation dialog).
                passwordField.SetTextWithoutNotify(editable ? password ?? "" : "");
                passwordField.interactable = editable && shown.Visibility != LobbyVisibility.InviteOnly;
            }
        }

        private void OnPasswordEdited(string text)
        {
            if (onChanged == null || shown == null) return;
            string next = string.IsNullOrEmpty(text) ? null : text;
            if (next == password) return;
            onChanged(shown.Clone(), next);
        }

        private void Report(Action<LobbySettings> change)
        {
            if (onChanged == null || shown == null) return;
            LobbySettings next = shown.Clone();
            change(next);
            onChanged(next, password);
        }

        private static void Fill(TMP_Dropdown dropdown, string[] labels, int value, Action<int> changed)
        {
            if (dropdown == null) return;
            dropdown.ClearOptions();
            dropdown.AddOptions(new System.Collections.Generic.List<string>(labels));
            dropdown.SetValueWithoutNotify(Mathf.Clamp(value, 0, labels.Length - 1));
            dropdown.onValueChanged.RemoveAllListeners();
            dropdown.onValueChanged.AddListener(v => { if (v >= 0 && v < labels.Length) changed(v); });
        }
    }
}
