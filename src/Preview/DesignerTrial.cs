using System;
using TitanWorlds.Configuration;
using TitanWorlds.Models;

namespace TitanWorlds.Preview
{
    // Captured once when opening the chooser. A second choice in that window
    // cannot silently rebase the operation onto a newer draft or profile file.
    internal sealed class DesignerOrigin
    {
        private readonly NewGameSettings _draft;
        private readonly GalaxyEdits _edits;
        private readonly string _json, _profile;
        private readonly UserProfileRevision _version;
        private readonly UserProfileStore _store;
        internal readonly GalaxyPreview Preview;
        internal readonly int Source;

        internal DesignerOrigin(NewGameSettings draft, GalaxyPreview preview, int source,
            UserProfileStore store, string profile, UserProfileRevision version)
        {
            _json = UserProfileJson.Serialize(draft);
            _draft = draft;
            _edits = draft.Edits;
            Preview = preview;
            Source = source;
            _store = store;
            _profile = profile;
            _version = version;
            if (profile != null) store.CheckVersion(profile, version);
        }

        internal bool Current(NewGameSettings draft, GalaxyPreview preview, string profile, UserProfileRevision version)
        {
            if (!ReferenceEquals(draft, _draft) || !ReferenceEquals(draft.Edits, _edits) ||
                !ReferenceEquals(Preview, preview) || profile != _profile || !ReferenceEquals(version, _version) ||
                UserProfileJson.Serialize(draft) != _json) return false;
            if (_profile != null) _store.CheckVersion(_profile, _version);
            return true;
        }

        internal DesignerTrial Template(DesignerTemplate template)
        {
            if (Source != 0) throw new InvalidOperationException();
            return new DesignerTrial(this, DesignerTemplates.Open(template), 1, template);
        }

        internal DesignerTrial Copy(int destination) =>
            new DesignerTrial(this, DesignerCopy.Prepare(_draft, Preview, Source, destination), destination, null);

        internal DesignerChanges Compare(GalaxyPreview result, GalaxyEdits edits, int destination) =>
            DesignerChanges.Compare(Preview, _edits, result, edits, edits.For(destination).Planets != null ? destination : 0);
    }

    // One scratch request. Its queue and settings are never exposed as a panel
    // start. Confirmation yields one detached draft and consumes the whole trial.
    internal sealed class DesignerTrial : IDisposable
    {
        private readonly PreviewRequests _queue = new PreviewRequests();
        private readonly DesignerOrigin _origin;
        private readonly NewGameSettings _candidate;
        internal readonly DesignerTemplate? Template;
        internal readonly int Destination;
        internal readonly PreviewRequest Request;
        internal GalaxyPreview Result => _queue.Result;
        internal DesignerChanges Changes { get; private set; }
        internal bool Computing => _queue.IsComputing(Request);
        internal bool Ready { get; private set; }
        internal bool CanApply => Ready && Result.MasterStartBlockReason == null;
        internal HostEdit CopyTarget() => _candidate.Edits.For(Destination).Clone();

        internal DesignerTrial(DesignerOrigin origin, NewGameSettings candidate, int destination, DesignerTemplate? template)
        {
            _origin = origin;
            _candidate = candidate;
            Template = template;
            Destination = destination;
            Request = _queue.BeginImmediate(candidate.Freeze());
        }

        // Called from the main thread. Dense previews may suspend between creation
        // and validation. A cancellation during either stage discards the result.
        internal void Advance(Func<PreviewRequest, GalaxySnapshot> generate)
        {
            if (!Computing || Request.Analysis?.Ready == false) return;
            try
            {
                if (Request.Analysis != null)
                {
                    if (!_queue.CompleteAnalysis(Request)) return;
                }
                else
                {
                    var snapshot = generate(Request);
                    if (!Computing) { Request.Release(); return; }
                    if (Request.Analysis != null) return;
                    if (!_queue.Complete(Request, GalaxyPreview.FromSnapshot(snapshot))) return;
                }
                if (!DesignerSystem.MatchesGalaxy(_candidate, Result))
                    throw new InvalidOperationException("The trial returned a different galaxy or body layout.");
                if (!Template.HasValue)
                {
                    Changes = _origin.Compare(Result, _candidate.Edits, Destination);
                    if (Changes == null)
                        throw new InvalidOperationException("The native system identities changed.");
                }
                Ready = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal NewGameSettings Take(NewGameSettings draft, GalaxyPreview preview, string profile, UserProfileRevision version)
        {
            try
            {
                if (!CanApply || !_origin.Current(draft, preview, profile, version)) return null;
                return _candidate.Clone();
            }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            Ready = false;
            Changes = null;
            _queue.Cancel();
        }
    }
}
