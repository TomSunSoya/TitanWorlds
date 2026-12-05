using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanWorlds.Plugin
{
    /// <summary>Retains failures until the main-thread dialog UI can display them.</summary>
    public sealed class TitanWorldsRuntime : MonoBehaviour
    {
        private sealed class PendingNotification
        {
            public string Message;
            public bool WarningLogged;
        }

        private static readonly Queue<PendingNotification> Pending = new Queue<PendingNotification>();
        private static volatile int _pendingCount;
        private float _nextVersionCheck;
        private float _nextNotificationAttempt;

        internal static void ClearNotifications()
        {
            lock (Pending)
            {
                Pending.Clear();
                _pendingCount = 0;
            }
        }

        internal static void Enqueue(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            lock (Pending)
            {
                // Repeated identical errors still have individual diagnostic records, but
                // should not force the player to dismiss an unbounded set of identical dialogs.
                foreach (PendingNotification existing in Pending)
                    if (string.Equals(existing.Message, message, StringComparison.Ordinal)) return;
                Pending.Enqueue(new PendingNotification { Message = message });
                _pendingCount = Pending.Count;
            }
        }

        private void Update()
        {
            if (TitanWorldsPlugin.IsActive && !TitanWorldsPlugin.GameVersionVerified && Time.unscaledTime >= _nextVersionCheck)
            {
                _nextVersionCheck = Time.unscaledTime + 1f;
                try { TitanWorldsPlugin.TryVerifyRuntimeVersion(); }
                catch (Exception e)
                {
                    TitanWorldsPlugin.SafeLogWarning("TW_VERSION_CHECK_ERROR " + e.GetType().Name + ": " + e.Message);
                }
            }

            if (_pendingCount == 0 || Time.unscaledTime < _nextNotificationAttempt ||
                UIDialogGroup.Instance == null || UIMessageBox.activeCount > 0)
                return; // A slow startup or an occupied modal is not permission to discard a failure.

            PendingNotification notification;
            lock (Pending) { notification = Pending.Count == 0 ? null : Pending.Peek(); }
            if (notification == null) return;

            try
            {
                UIMessageBox box = UIMessageBox.Show("Titan Worlds", notification.Message, "OK", 3);
                if (box != null)
                {
                    lock (Pending)
                    {
                        if (Pending.Count > 0 && ReferenceEquals(Pending.Peek(), notification))
                            Pending.Dequeue();
                        _pendingCount = Pending.Count;
                    }
                    return;
                }
                RetryLater(notification, "message box could not be created");
            }
            catch (Exception e)
            {
                RetryLater(notification, e.GetType().Name + ": " + e.Message);
            }
        }

        private void RetryLater(PendingNotification notification, string reason)
        {
            _nextNotificationAttempt = Time.unscaledTime + 1f;
            if (!notification.WarningLogged)
            {
                notification.WarningLogged = true;
                TitanWorldsPlugin.SafeLogWarning("TW_NOTIFY_RETRY " + reason +
                    "; failure notification retained until the UI is available.");
            }
        }
    }
}
