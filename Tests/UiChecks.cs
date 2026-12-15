using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Crate;

internal static class UiChecks
{
    // Run the app with a fresh test profile and generated audio. Never use a saved Plex session.
    public static async Task Run(CoreWebView2 core, Func<string, Task> capture)
    {
        async Task Until(string expression)
        {
            for (int i = 0; i < 180; ++i)
            {
                if (await core.ExecuteScriptAsync("!!(" + expression + ")") == "true") return;
                await Task.Delay(90);
            }
            throw new Exception("UI timeout waiting for " + expression);
        }

        async Task Click(string selector)
        {
            await Until("document.querySelector('" + selector + "')");
            var result = await core.ExecuteScriptAsync("(() => { document.querySelector('" + selector + "').click(); return true; })()");
            if (result != "true") throw new Exception("Could not click " + selector);
        }

        await Until("document.querySelectorAll('.tile').length === 15");
        await Click(".tile-body");
        await Until("document.querySelectorAll('.songs .record').length === 7");
        await capture("album-detail");
        await Click(".details [data-act=download]");
        await Click("[data-nav=tracks]");
        await Until("document.querySelectorAll('.songs .record').length === 90");
        await core.ExecuteScriptAsync("document.querySelector('input#search').value='Aperture';document.querySelector('input#search').dispatchEvent(new Event('input',{bubbles:true}))");
        await Until("document.querySelectorAll('.songs .record').length === 1");
        await Click(".row [data-act=download]");
        await Click("[data-nav=artists]");
        await Until("document.querySelectorAll('.tile').length === 8");
        await Click(".tile-body");
        await Until("document.querySelectorAll('.tile').length === 2");
        await capture("artist-detail");
        await Click(".details [data-act=download]");
        await Click("[data-nav=playlists]");
        await Until("document.querySelectorAll('.tile').length === 4");
        await Click(".tile-body");
        await Until("document.querySelector('.details h2').textContent === 'In the Stacks'");
        await Click(".details [data-act=download]");
        await Click("[data-nav=folders]");
        await Click(".filename.dir");
        await Click(".filename.dir");
        await Until("document.querySelectorAll('.filename:not(.dir)').length === 6");
        await capture("files");
        await Click(".details [data-act=download]");
        await Click(".row [data-pick]");
        await Click("[data-act=downloadPicked]");
        await Click("[data-nav=downloads]");
        await Until("document.querySelectorAll('.job.completed').length === 6");
        await capture("queue");
        var root = Path.Combine(Host.Profile, "Music");
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        if (files.Length != 7 + 12 + 13 || files.Any(f => !f.EndsWith(".wav") || new FileInfo(f).Length <= 44) ||
            !File.Exists(Path.Combine(root, "Amber Arc", "Glass Atlas", "01 - Aperture.wav")) ||
            Directory.GetFiles(Path.Combine(root, "Playlists", "In the Stacks"), "?? - *.wav").Length != 13)
            throw new Exception("Album, artist, track, folder or playlist files were not correctly saved.");
        await Click("[data-act=browseDownloads]");
        await Until("document.querySelectorAll('.files .disk').length === 3");
        await Click(".filename.dir");
        await Click(".filename.dir");
        await Until("document.querySelectorAll('.files .disk').length === 6 && document.querySelector('.filename').textContent.trim() === '01 - Aperture.wav'");
        await capture("local");
        await Click("[data-nav=downloads]");
        await Click("[data-act=clear]");
        await Until("!document.querySelector('.job')");
        await Click("[data-act=settings]");
        await Until("document.querySelector('dialog').open");
        await Until("document.querySelector('#updateVersion').textContent.includes('" + UpdateService.Current + "')");
        await Click("#autoUpdates");
        for (int attempt = 0; Preferences.Read().AutoUpdates; attempt++)
        {
            if (attempt >= 40) throw new Exception("Update preference not saved");
            await Task.Delay(50);
        }
        await Click("#autoUpdates");
        await Until("document.querySelector('#autoUpdates').checked");
        await capture("settings");
        await Click("[data-act=checkUpdates]");
        await Until("document.querySelector('#updates').dataset.status === 'available'");
        await Click("dialog [data-act=close]");
        void Update(string status, int progress = 0) =>
            core.PostWebMessageAsJson(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                type = "update", status, auto = true, current = UpdateService.Current.ToString(), latest = "1.2.0",
                notes = "Faster music browsing.\nImproved folder downloads.", message = "", progress, @checked = "just now"
            }));
        await Until("!document.querySelector('[data-act=updates]').hidden");
        await Click("[data-act=updates]");
        await Until("document.querySelector('#updates').dataset.status === 'available' && !document.querySelector('[data-act=installUpdate]').hidden");
        await capture("available");
        Update("downloading", 64);
        await Until("document.querySelector('#updateProgress').value === 64 && !document.querySelector('#updateTransfer').hidden");
        await capture("transfer");
        Update("current");
        await Until("document.querySelector('#updates').dataset.status === 'current'");
        await Click("dialog [data-act=close]");
    }
}
