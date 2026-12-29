using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using TitanWorlds.Models;
using TitanWorlds.Validation;

namespace TitanWorlds.Preview
{
    // Only the private, detached data from a completed panel generation may
    // cross this boundary. No GameDesc, GalaxyData, UI, LDB or logging here.
    internal sealed class PreviewAnalysis : IDisposable
    {
        internal const int MinimumBodies = 512;
        internal static bool ShouldDefer(P2Contract contract, bool panelRequest, bool expandedPreview) =>
            panelRequest && expandedPreview && contract.UsesNaturalLayout && contract.TotalBodies >= MinimumBodies;

        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Task _task;
        private ExceptionDispatchInfo _failure;
        private GalaxyPreview _result;
        private string _fingerprint;

        internal PreviewAnalysis(GalaxySnapshot snapshot, P2Contract contract, bool measure)
        {
            CancellationToken token = _stop.Token;
            _task = Task.Run(() => Analyze(snapshot, contract, token, measure));
        }

        internal bool Ready => _task.IsCompleted;
        internal long VerificationTicks { get; private set; }
        internal long DisplayTicks { get; private set; }

        private void Analyze(GalaxySnapshot snapshot, P2Contract contract, CancellationToken token, bool measure)
        {
            try
            {
                long started = measure ? Stopwatch.GetTimestamp() : 0;
                token.ThrowIfCancellationRequested();
                P2ContractJson.ComputePreviewDigests(contract, token);
                token.ThrowIfCancellationRequested();
                GalaxyValidator.ValidatePreparedPreview(snapshot, contract);
                token.ThrowIfCancellationRequested();
                long display = measure ? Stopwatch.GetTimestamp() : 0;
                VerificationTicks = display - started;
                _result = GalaxyPreview.FromSnapshot(snapshot);
                _fingerprint = contract.InputFingerprint;
                if (measure) DisplayTicks = Stopwatch.GetTimestamp() - display;
            }
            catch (Exception error)
            {
                // Observe errors even if the panel is closed or the request was
                // superseded. Only the owner of the current request reports them.
                if (!token.IsCancellationRequested) _failure = ExceptionDispatchInfo.Capture(error);
            }
        }

        internal GalaxyPreview Read(out string fingerprint)
        {
            if (!Ready) throw new InvalidOperationException("The preview is still being verified.");
            _failure?.Throw();
            if (_result == null || string.IsNullOrEmpty(_fingerprint))
                throw new InvalidOperationException("The preview has no verified generation result.");
            fingerprint = _fingerprint;
            return _result;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _stop.Dispose();
        }
    }
}
