using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pour
{
    // The entry point Pour.exe finds in Pour.Osu.dll (OsuHost.TryLoad): everything the base asks of osu! Mode.
    sealed class OsuModule : IOsuModule
    {
        public IOsuLink ParseLink(string url, bool asSkin)
        {
            var link = OsuLink.Parse(url, asSkin);
            return link.Kind == OsuKind.None ? null : link;
        }

        public async Task<OsuRunResult> RunAsync(IOsuLink link, Settings s, Action<string, double> progress, Action<string> title, CancellationToken ct)
        {
            var r = await OsuGet.RunAsync((OsuLink)link, OsuGetOptions.From(s), progress, title, ct).ConfigureAwait(false);
            return r == null ? null : new OsuRunResult { Note = r.Note, FilePath = r.FilePath, HeldPath = r.HeldPath };
        }

        // files still waiting from last time get their rows back
        public IEnumerable<Job> HeldJobs()
        {
            foreach (var held in OsuGet.Waiting())
            {
                string url = OsuGet.LinkOf(held);
                bool skin = held.EndsWith(".osk", StringComparison.OrdinalIgnoreCase);
                var link = OsuLink.Parse(url, skin);
                if (link.Kind == OsuKind.None || link.Kind == OsuKind.Browser) link = new OsuLink { Kind = skin ? OsuKind.Skin : OsuKind.Map, Url = url };
                yield return new Job
                {
                    Url = url, Osu = link, State = JobState.Done, Progress = 1, HeldPath = held, Note = "Waiting for you to open osu!",
                    Title = skin ? Path.GetFileNameWithoutExtension(held) : Regex.Replace(OsuGet.TitleFromFileName(held, link.SetId) ?? Path.GetFileNameWithoutExtension(held), @"^\d+\s+", "")
                };
            }
        }

        public void Discard(string heldPath) => OsuGet.Discard(heldPath);
        public List<OsuDelivered> DeliverWaiting() => OsuGet.DeliverWaiting();
        public int WaitingCount => OsuGet.Waiting().Count;
        public void OpenLazer(Settings s) => OsuGet.OpenLazer(OsuGetOptions.From(s));
        public void CleanTemp() { OsuGet.CleanTemp(); OsuSkinArchive.CleanTemp(); }
        public bool Busy => OsuEngine.IsBusy;
        public void Shutdown() => OsuEngine.KillSyncAndCleanup();
        public IOsuUi CreateUi(PourPanel panel) => new OsuUi(panel);
    }
}
