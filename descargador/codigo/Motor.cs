using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DescargadorDeListas
{
    class Opciones
    {
        public string Enlace, Carpeta;
        public bool Lista, Mp3;
        public int Altura;   // 0 = la máxima disponible
        public int Kbps;
    }

    class Resultado
    {
        public int Listos;
        public readonly List<string> Errores = new List<string>();
        public string UltimoArchivo;
    }

    /// <summary>Hace el trabajo real con yt-dlp y ffmpeg. No sabe nada de la ventana.</summary>
    class Motor
    {
        const string GitHub = "https://github.com/";
        const string UrlYtDlp = GitHub + "yt-dlp/yt-dlp/releases/latest/download/";
        const string UrlFfmpeg = GitHub + "yt-dlp/FFmpeg-Builds/releases/download/latest/";
        const string ZipFfmpeg = "ffmpeg-master-latest-win64-gpl-shared.zip";
        const string UrlDeno = GitHub + "denoland/deno/releases/latest/download/";
        const string ZipDeno = "deno-x86_64-pc-windows-msvc.zip";

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DescargadorDeListas");

        static string YtDlp { get { return Path.Combine(Dir, "yt-dlp.exe"); } }
        static string Ffmpeg { get { return Path.Combine(Dir, "ffmpeg.exe"); } }
        static string Ffprobe { get { return Path.Combine(Dir, "ffprobe.exe"); } }
        static string Deno { get { return Path.Combine(Dir, "deno.exe"); } }

        readonly Action<string> estado;      // texto corto bajo la barra
        readonly Action<double> avance;      // 0 a 100; negativo = sin porcentaje
        readonly Action<string> registro;    // línea en el historial
        readonly CancellationToken cancel;

        public Motor(Action<string> estado, Action<double> avance, Action<string> registro, CancellationToken cancel)
        {
            this.estado = estado; this.avance = avance; this.registro = registro; this.cancel = cancel;
        }

        // ---------- Componentes ----------

        public void PrepararComponentes(bool paraDescargar)
        {
            Directory.CreateDirectory(Dir);
            // ffprobe y ffmpeg se extraen al final (después de sus DLL): si están, el resto también.
            if (!File.Exists(Ffmpeg) || !File.Exists(Ffprobe))
                BajarZip("conversor de audio y video", UrlFfmpeg + ZipFfmpeg, UrlFfmpeg + "checksums.sha256", ZipFfmpeg, "/bin/");
            if (!paraDescargar) return;
            if (!File.Exists(Deno))
                BajarZip("lector de páginas", UrlDeno + ZipDeno, UrlDeno + ZipDeno + ".sha256sum", null, "");
            string marca = Path.Combine(Dir, "actualizado.txt");
            if (!File.Exists(YtDlp))
            {
                string tmp = Bajar("descargador", UrlYtDlp + "yt-dlp.exe", UrlYtDlp + "SHA2-256SUMS", "yt-dlp.exe");
                File.Move(tmp, YtDlp);
                File.WriteAllText(marca, "");
            }
            else if (!File.Exists(marca) || DateTime.UtcNow - File.GetLastWriteTimeUtc(marca) > TimeSpan.FromDays(1))
            {
                // YouTube cambia seguido; sin actualizar, yt-dlp deja de funcionar a las pocas semanas.
                estado("Buscando actualizaciones…"); avance(-1);
                try
                {
                    if (Ejecutar(YtDlp, new[] { "--ignore-config", "-U" }, null, null) == 0) File.WriteAllText(marca, "");
                    else registro("No se pudo buscar actualizaciones; se sigue con la versión actual.");
                }
                catch (IOException) { }
            }
        }

        void BajarZip(string nombre, string url, string urlSuma, string archivoSuma, string filtro)
        {
            string zip = Bajar(nombre, url, urlSuma, archivoSuma);
            estado("Instalando " + nombre + "…"); avance(-1);
            using (var z = new ZipArchive(File.OpenRead(zip), ZipArchiveMode.Read))
            {
                var entradas = z.Entries
                    .Where(e => e.Name != "" && ("/" + e.FullName).Contains(filtro) && e.Name != "ffplay.exe")
                    .OrderBy(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                foreach (var e in entradas)
                {
                    cancel.ThrowIfCancellationRequested();
                    string destino = Path.Combine(Dir, e.Name), parcial = destino + ".parcial";
                    using (var o = e.Open())
                    using (var d = File.Create(parcial)) o.CopyTo(d);
                    File.Delete(destino);
                    File.Move(parcial, destino);
                }
            }
            File.Delete(zip);
        }

        /// <summary>Baja un archivo, comprueba su suma SHA-256 publicada y devuelve la ruta temporal.</summary>
        string Bajar(string nombre, string url, string urlSuma, string archivoSuma)
        {
            string tmp = Path.Combine(Dir, "descarga.tmp");
            using (var resp = Pedir(url))
            using (var ent = resp.GetResponseStream())
            using (var sal = File.Create(tmp))
            {
                long total = resp.ContentLength, hecho = 0;
                var buf = new byte[1 << 16];
                var reloj = Stopwatch.StartNew(); long ultimo = -1000;
                int n;
                while ((n = ent.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sal.Write(buf, 0, n); hecho += n;
                    if (reloj.ElapsedMilliseconds - ultimo < 150) continue;
                    ultimo = reloj.ElapsedMilliseconds;
                    estado(string.Format("Preparando (solo la primera vez): {0}, {1} de {2} MB",
                        nombre, hecho >> 20, total > 0 ? (total >> 20).ToString() : "?"));
                    avance(total > 0 ? 100.0 * hecho / total : -1);
                }
            }
            string sumas;
            using (var resp = Pedir(urlSuma))
            using (var r = new StreamReader(resp.GetResponseStream())) sumas = r.ReadToEnd();
            string real;
            using (var f = File.OpenRead(tmp))
            using (var sha = SHA256.Create())
                real = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
            bool ok = sumas.ToLowerInvariant().Split('\n').Any(l =>
                l.Contains(real) && (archivoSuma == null || l.Trim().EndsWith(archivoSuma)));
            if (!ok)
            {
                File.Delete(tmp);
                throw new IOException("El componente «" + nombre + "» llegó dañado. Inténtalo de nuevo.");
            }
            return tmp;
        }

        static HttpWebResponse Pedir(string url)
        {
            var p = (HttpWebRequest)WebRequest.Create(url);
            p.UserAgent = "DescargadorDeListas";
            p.Timeout = 30000; p.ReadWriteTimeout = 30000;
            return (HttpWebResponse)p.GetResponse();
        }

        // ---------- Descargar ----------

        public static List<string> Argumentos(Opciones o)
        {
            var a = new List<string> {
                "--ignore-config", "--no-colors", "--newline", "--encoding", "utf-8",
                "--ffmpeg-location", Dir, "--js-runtimes", "deno:" + Deno,
                "--windows-filenames", "--no-mtime", "--embed-metadata",
                "--no-quiet", "--progress",
                "--progress-template", "download:@P|%(info.playlist_autonumber|1)s|%(info.n_entries|1)s|%(progress.downloaded_bytes|0)s|%(progress.total_bytes,progress.total_bytes_estimate|0)s|%(info.title)s",
                "--print", "after_move:@F|%(filepath)s",
                "-P", o.Carpeta
            };
            string nombre = "%(title).120B [%(id)s].%(ext)s";
            if (o.Lista) a.AddRange(new[] { "--yes-playlist", "-o",
                "%(playlist_title,playlist_id|Lista).100B/%(playlist_index|0)03d - " + nombre });
            else a.AddRange(new[] { "--no-playlist", "--playlist-items", "1", "-o", nombre });

            if (o.Mp3)
                a.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", o.Kbps + "K",
                    "--embed-thumbnail", "--convert-thumbnails", "jpg" });
            else
                // Entre opciones de igual tamaño prefiere H.264 + AAC, que Windows reproduce sin instalar nada.
                a.AddRange(new[] { "-f", "bv*+ba/b", "--merge-output-format", "mp4", "--remux-video", "mp4",
                    "-S", (o.Altura > 0 ? "res:" + o.Altura : "res") + ",vcodec:h264,acodec:aac" });
            a.Add("--"); a.Add(o.Enlace);
            return a;
        }

        public Resultado Descargar(Opciones o)
        {
            var r = new Resultado();
            Directory.CreateDirectory(o.Carpeta);
            estado("Leyendo el enlace…"); avance(-1);
            int cod = Ejecutar(YtDlp, Argumentos(o), l =>
            {
                if (l.StartsWith("@P|"))
                {
                    var p = l.Split(new[] { '|' }, 6);
                    double hecho = Num(p[3]), total = Num(p[4]);
                    double pct = total > 0 ? Math.Min(100, 100 * hecho / total) : -1;
                    estado(string.Format("{0} de {1}{2}: {3}", p[1], p[2],
                        pct >= 0 ? " (" + (int)pct + " %)" : "", p[5]));
                    avance(pct);
                }
                else if (l.StartsWith("@F|"))
                {
                    r.Listos++;
                    r.UltimoArchivo = l.Substring(3);
                    registro("✔ " + Path.GetFileName(r.UltimoArchivo));
                }
                else if (l.StartsWith("[ExtractAudio]")) { estado("Convirtiendo a MP3…"); avance(-1); }
                else if (l.StartsWith("[Merger]")) { estado("Uniendo imagen y sonido…"); avance(-1); }
            }, l =>
            {
                if (!l.StartsWith("ERROR:")) return;
                string m = Traducir(l.Substring(6).Trim());
                r.Errores.Add(m);
                registro("✖ " + m);
            });
            if (cod != 0 && r.Errores.Count == 0)
            {
                r.Errores.Add("El descargador terminó con un error (código " + cod + ").");
                registro("✖ " + r.Errores[0]);
            }
            return r;
        }

        static double Num(string s)
        {
            double d;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static string Traducir(string e)
        {
            string s = e.ToLowerInvariant();
            if (s.Contains("not a bot")) return "YouTube pide comprobar que no eres un robot. Espera un rato y prueba de nuevo, o usa otra conexión a internet.";
            if (s.Contains("playlist does not exist")) return "La lista no existe o es privada.";
            if (s.Contains("private video")) return "Video privado, no se puede descargar: " + e;
            if (s.Contains("confirm your age")) return "Video con restricción de edad, no se puede descargar: " + e;
            if (s.Contains("video unavailable") || s.Contains("not available")) return "Video no disponible: " + e;
            if (s.Contains("no space left")) return "No queda espacio en el disco.";
            if (s.Contains("getaddrinfo") || s.Contains("failed to resolve") || s.Contains("timed out")) return "Falló la conexión a internet: " + e;
            if (s.Contains("unsupported url")) return "Ese enlace no contiene un video o lista que se pueda descargar.";
            return e;
        }

        // ---------- Convertir archivos propios ----------

        public Resultado Convertir(IList<string> archivos, string carpeta, int kbps)
        {
            var r = new Resultado();
            Directory.CreateDirectory(carpeta);
            for (int i = 0; i < archivos.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string origen = archivos[i], nombre = Path.GetFileNameWithoutExtension(origen);
                estado(string.Format("Convirtiendo {0} de {1}: {2}", i + 1, archivos.Count, nombre));
                avance(100.0 * i / archivos.Count);
                string destino = Path.Combine(carpeta, nombre + ".mp3");
                for (int n = 2; File.Exists(destino); n++)
                    destino = Path.Combine(carpeta, nombre + " (" + n + ").mp3");
                string ultima = "", parcial = destino + ".parcial";
                int cod;
                try
                {
                    cod = Ejecutar(Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                        "-i", origen, "-vn", "-map", "0:a:0", "-c:a", "libmp3lame", "-b:a", kbps + "k",
                        "-f", "mp3", parcial }, null, l => ultima = l);
                    if (cod == 0) File.Move(parcial, destino);
                }
                finally { try { File.Delete(parcial); } catch (IOException) { } }
                if (cod == 0) { r.Listos++; r.UltimoArchivo = destino; registro("✔ " + Path.GetFileName(destino)); }
                else
                {
                    string m = Path.GetFileName(origen) + ": " + (ultima.Contains("matches no streams") || ultima.Contains("Error opening output files")
                        ? "no tiene sonido." : "no se pudo convertir. " + ultima);
                    r.Errores.Add(m); registro("✖ " + m);
                }
            }
            return r;
        }

        // ---------- Procesos ----------

        int Ejecutar(string exe, IEnumerable<string> args, Action<string> salida, Action<string> error)
        {
            cancel.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(exe, string.Join(" ", args.Select(Comillas)))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null && salida != null) salida(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && error != null) error(e.Data); };
                p.Start();
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                using (cancel.Register(() => Matar(p))) p.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                return p.ExitCode;
            }
        }

        static void Matar(Process p)
        {
            try
            {
                // yt-dlp.exe abre procesos hijos (incluido ffmpeg): hay que cerrar el árbol completo.
                using (var k = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id)
                    { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(5000);
            }
            catch (Exception) { }
            try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
        }

        /// <summary>Entrecomilla un argumento según las reglas de Windows (CommandLineToArgvW).</summary>
        public static string Comillas(string a)
        {
            var sb = new StringBuilder("\"");
            int barras = 0;
            foreach (char c in a)
            {
                if (c == '\\') { barras++; continue; }
                sb.Append('\\', c == '"' ? barras * 2 + 1 : barras);
                barras = 0;
                sb.Append(c);
            }
            return sb.Append('\\', barras * 2).Append('"').ToString();
        }
    }
}
