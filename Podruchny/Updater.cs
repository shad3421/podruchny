using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;

// Проверка и установка обновлений через GitHub Releases.
// В релизе должен быть файл Podruchny_Setup.exe, а тег релиза — номер версии (v1.0.2).
class UpdateInfo
{
    public bool Ok;            // удалось ли связаться с GitHub
    public bool Newer;         // есть ли версия новее установленной
    public string Version = "";
    public string Url = "";    // прямая ссылка на Podruchny_Setup.exe
    public string Error = "";
}

static class Updater
{
    public const string Repo = "shad3421/podruchny";
    public const string AssetName = "Podruchny_Setup.exe";

    public static Version Current
    {
        get { return Assembly.GetExecutingAssembly().GetName().Version; }
    }

    public static string CurrentText
    {
        get { var v = Current; return v.Major + "." + v.Minor + "." + v.Build; }
    }

    static void Prepare(WebClient wc)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
        wc.Headers[HttpRequestHeader.UserAgent] = "Podruchny-Updater";
    }

    static bool TryParse(string tag, out Version v)
    {
        v = null;
        if (String.IsNullOrEmpty(tag)) return false;
        tag = tag.Trim();
        if (tag.StartsWith("v") || tag.StartsWith("V")) tag = tag.Substring(1);
        if (tag.Split(new char[] { '.' }).Length == 3) tag += ".0";
        return Version.TryParse(tag, out v);
    }

    // Запрос идёт в фоне, onDone вызывается из фонового потока.
    public static void Check(Action<UpdateInfo> onDone)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var info = new UpdateInfo();
            try
            {
                string json;
                using (var wc = new WebClient())
                {
                    Prepare(wc);
                    wc.Encoding = System.Text.Encoding.UTF8;
                    json = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
                }
                var obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                string tag = Convert.ToString(obj["tag_name"]);
                Version v;
                if (!TryParse(tag, out v)) throw new Exception("Непонятный номер версии в релизе: " + tag);
                info.Version = v.Major + "." + v.Minor + "." + v.Build;
                var assets = obj.ContainsKey("assets") ? obj["assets"] as ArrayList : null;
                if (assets != null)
                    foreach (var a in assets)
                    {
                        var d = a as Dictionary<string, object>;
                        if (d != null && String.Equals(Convert.ToString(d["name"]), AssetName, StringComparison.OrdinalIgnoreCase))
                            info.Url = Convert.ToString(d["browser_download_url"]);
                    }
                info.Ok = true;
                info.Newer = new Version(v.Major, v.Minor, v.Build) > new Version(Current.Major, Current.Minor, Current.Build) && info.Url != "";
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                info.Error = r != null && r.StatusCode == HttpStatusCode.NotFound
                    ? "Релизы пока не опубликованы." : "Нет связи с GitHub: " + ex.Message;
            }
            catch (Exception ex) { info.Error = ex.Message; }
            onDone(info);
        });
    }

    // Скачивает установщик и запускает его тихо; он закроет программу, обновит её и запустит снова.
    public static void DownloadAndRun(UpdateInfo info, Action<int> progress, Action<string> done)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "Podruchny_Setup_" + info.Version + ".exe");
                if (File.Exists(path)) File.Delete(path);
                var finished = new ManualResetEvent(false);
                Exception err = null;
                using (var wc = new WebClient())
                {
                    Prepare(wc);
                    wc.DownloadProgressChanged += (s, e) => progress(e.ProgressPercentage);
                    wc.DownloadFileCompleted += (s, e) => { err = e.Error; finished.Set(); };
                    wc.DownloadFileAsync(new Uri(info.Url), path);
                    finished.WaitOne();
                }
                if (err != null) throw err;
                if (new FileInfo(path).Length < 100000) throw new Exception("Файл обновления скачался не полностью.");
                Process.Start(new ProcessStartInfo(path, "/silent /launch") { UseShellExecute = true });
                done(null);
            }
            catch (Exception ex) { done(ex.Message); }
        });
    }
}
