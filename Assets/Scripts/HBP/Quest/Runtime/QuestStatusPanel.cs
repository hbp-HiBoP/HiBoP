using UnityEngine.Events;
using System;
using UnityEngine;
using UnityEngine.UI;
using HBP.Transfer.Transport;

namespace HBP.Quest
{
    /// <summary>Serialized world-space Quest connection window content.</summary>
    public sealed class QuestStatusPanel : MonoBehaviour
    {
        [SerializeField] private Text code;
        [SerializeField] private Text address;
        [SerializeField] private Text countdown;
        [SerializeField] private Image lifetimeGauge;
        [SerializeField] private GameObject timer;
        [SerializeField] private Button newAssociation;
        [SerializeField] private GameObject unpairedContent;
        [SerializeField] private GameObject pairedContent;
        [SerializeField] private Text pairedDesktop;
        [SerializeField] private Text connectionStatus;
        [SerializeField] private Text usbStatus;
        [SerializeField] private Button retryUsb;
        public UnityEvent OnNewAssociationRequested { get; } = new();
        public UnityEvent OnRetryUsbRequested { get; } = new();

        private void Awake()
        {
            newAssociation.onClick.AddListener(OnNewAssociationRequested.Invoke);
            if (retryUsb) retryUsb.onClick.AddListener(OnRetryUsbRequested.Invoke);
        }

        public void ShowUsb(string message, bool canRetry)
        {
            if (usbStatus)
            {
                usbStatus.text = message ?? "";
                usbStatus.gameObject.SetActive(!string.IsNullOrEmpty(message));
            }

            if (retryUsb) retryUsb.gameObject.SetActive(canRetry);
        }

        public void ShowPairing(PairingStatus state, string addresses, bool hasNetwork = true, bool codeRequested = false)
        {
            unpairedContent.SetActive(true);
            pairedContent.SetActive(false);
            bool available = state.Phase == PairingPhase.Available;
            connectionStatus.text = state.Phase switch
            {
                PairingPhase.Authenticating => "Verifying pairing code",
                PairingPhase.InstallingGlobals => "Setting up Desktop data",
                PairingPhase.AttemptsExhausted => "Too many attempts. Restart HiBoP on Quest to pair again.",
                _ when !hasNetwork => "Waiting for a Wi-Fi or USB network",
                _ => codeRequested ? "Enter this code on Desktop" : "Waiting for Desktop"
            };
            SetDetails(available ? state.Code.Substring(0, 3) + " " + state.Code.Substring(3) : "", addresses);
            timer.SetActive(available);
            int seconds = (int)Math.Ceiling(state.Remaining.TotalSeconds);
            countdown.text = $"{seconds / 60:00}:{seconds % 60:00}";
            lifetimeGauge.fillAmount = Mathf.Clamp01((float)(state.Remaining.TotalSeconds / QuestPairing.CodeLifetime.TotalSeconds));
            newAssociation.gameObject.SetActive(false);
        }

        public void ShowPaired(string desktopAddress, bool canForget, string status = "Waiting for Desktop")
        {
            connectionStatus.text = status;
            unpairedContent.SetActive(false);
            pairedContent.SetActive(true);
            pairedDesktop.text = string.IsNullOrEmpty(desktopAddress) ? "Desktop" : $"Desktop ({desktopAddress})";
            newAssociation.gameObject.SetActive(true);
            newAssociation.interactable = canForget;
        }

        public void ShowUnavailable(string details)
        {
            connectionStatus.text = details;
            unpairedContent.SetActive(true);
            pairedContent.SetActive(false);
            SetDetails("", "");
            timer.SetActive(false);
            newAssociation.gameObject.SetActive(false);
        }

        public void Hide()
        {
            GetComponent<QuestWindow>()?.Close();
        }

        public void ShowRequestedCode()
        {
            GetComponent<QuestWindow>()?.Open();
        }

        private void SetDetails(string pairingCode, string addresses)
        {
            code.text = pairingCode;
            code.gameObject.SetActive(!string.IsNullOrEmpty(pairingCode));
            address.text = addresses ?? "";
            address.gameObject.SetActive(!string.IsNullOrEmpty(addresses));
        }
    }
}
