using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Password for a protected lobby. Stays open while the join runs, so a wrong password is shown in place.
    // Enter does not submit (S06: Enter belongs to the chat) — OK button; Esc or Cancel closes, also during the join.
    public sealed class LobbyPasswordPromptUI : MonoBehaviour
    {
        [SerializeField] private TMP_InputField passwordField;
        [SerializeField] private Button okButton, cancelButton;
        [SerializeField] private TMP_Text errorText;

        private Action<string> onSubmit;
        private Action onCancel;
        private bool busy;

        public bool IsShowing { get; private set; }

        private void Awake()
        {
            if (okButton != null) okButton.onClick.AddListener(Submit);
            if (cancelButton != null) cancelButton.onClick.AddListener(Cancel);
        }

        public void Show(Action<string> submit, Action cancel)
        {
            onSubmit = submit;
            onCancel = cancel;
            busy = false;
            if (passwordField != null) passwordField.text = "";
            ShowError(null);
            IsShowing = true;
            gameObject.SetActive(true);
            UIFocusUtility.SetModal(this, gameObject, ModalBlock.Full, okButton);
            RefreshButtons();
            if (passwordField != null) { passwordField.Select(); passwordField.ActivateInputField(); }
        }

        public void Hide()
        {
            if (!IsShowing) return;
            gameObject.SetActive(false);
        }

        // While the join runs OK is off (Cancel stays: it abandons the join); the browser ends it with ShowError
        // (wrong password) or Hide.
        public void SetBusy(bool value)
        {
            busy = value;
            RefreshButtons();
        }

        public void ShowError(string text)
        {
            if (errorText == null) return;
            errorText.text = text ?? "";
            errorText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        private void Update()
        {
            if (IsShowing && UIFocusUtility.WasEscapePressed(this)) Cancel();
        }

        private void Submit()
        {
            if (!IsShowing || busy) return;
            string password = passwordField != null ? passwordField.text : "";
            if (string.IsNullOrEmpty(password)) { ShowError("Enter the password"); return; }
            ShowError(null);
            onSubmit?.Invoke(password);
        }

        private void Cancel()
        {
            if (!IsShowing) return;
            Action cancel = onCancel;
            Hide();
            cancel?.Invoke();
        }

        private void RefreshButtons()
        {
            if (okButton != null) okButton.interactable = !busy;
        }

        private void OnDisable()
        {
            IsShowing = false;
            busy = false;
            onSubmit = null;
            onCancel = null;
            UIFocusUtility.SetModal(this, null);
        }
    }
}
