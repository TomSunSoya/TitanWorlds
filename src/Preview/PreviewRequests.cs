using System;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Preview
{
    public enum PreviewStatus
    {
        Idle,
        Pending,
        Computing,
        Succeeded,
        Failed
    }

    public sealed class PreviewRequest
    {
        internal PreviewRequest(FrozenNewGameSettings settings, double readyAt)
        {
            Settings = settings;
            ReadyAt = readyAt;
        }

        public FrozenNewGameSettings Settings { get; }
        internal double ReadyAt { get; }
    }

    /// <summary>Single-threaded request state. The caller runs the generator on Unity's main thread.</summary>
    public sealed class PreviewRequests
    {
        private const double QuietSeconds = 0.25;
        private PreviewRequest _latest;

        public PreviewStatus Status { get; private set; }
        public string Error { get; private set; }
        public GalaxyPreview Result { get; private set; }

        public void Schedule(NewGameSettings settings, double now)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Cancel();
            try
            {
                _latest = new PreviewRequest(settings.Freeze(), now + QuietSeconds);
                Status = PreviewStatus.Pending;
            }
            catch (TitanWorldsGenerationException e)
            {
                Error = e.Reason;
                Status = PreviewStatus.Failed;
            }
        }

        public bool TryTake(double now, out PreviewRequest request)
        {
            request = null;
            if (Status != PreviewStatus.Pending || now < _latest.ReadyAt) return false;
            request = _latest;
            Status = PreviewStatus.Computing;
            return true;
        }

        internal PreviewRequest BeginImmediate(FrozenNewGameSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Cancel();
            _latest = new PreviewRequest(settings, 0);
            Status = PreviewStatus.Computing;
            return _latest;
        }

        public bool Complete(PreviewRequest request, GalaxyPreview preview)
        {
            if (!IsComputing(request)) return false;
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            Result = preview;
            Status = PreviewStatus.Succeeded;
            return true;
        }

        public bool Fail(PreviewRequest request, string error)
        {
            if (!IsComputing(request)) return false;
            Error = string.IsNullOrWhiteSpace(error) ? "Preview failed. Change a setting and try again." : error;
            Status = PreviewStatus.Failed;
            return true;
        }

        public bool TryGetStart(out FrozenNewGameSettings settings)
        {
            settings = Status == PreviewStatus.Succeeded && Result.MasterStartBlockReason == null
                ? _latest.Settings : null;
            return settings != null;
        }

        public void Cancel()
        {
            _latest = null;
            Error = null;
            Result = null;
            Status = PreviewStatus.Idle;
        }

        private bool IsComputing(PreviewRequest request)
        {
            return request != null && ReferenceEquals(_latest, request) && Status == PreviewStatus.Computing;
        }
    }
}
