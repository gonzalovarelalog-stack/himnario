using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DescargadorDeListas
{
    static class Programa
    {
        [STAThread]
        static void Main()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Ventana());
        }
    }

    class Ventana : Form
    {
        static readonly int[] Alturas = { 1080, 720, 480, 360, 0 };
        static readonly int[] Kbps = { 192, 320, 128 };

        readonly TextBox enlace = new TextBox { Dock = DockStyle.Fill };
        readonly Button pegar = Boton("Pegar");
        readonly CheckBox lista = new CheckBox { Text = "Descargar la lista completa", AutoSize = true, Checked = true };
        readonly RadioButton video = new RadioButton { Text = "Video (MP4)", AutoSize = true, Checked = true };
        readonly RadioButton mp3 = new RadioButton { Text = "Solo música (MP3)", AutoSize = true };
        readonly ComboBox calidad = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
        readonly TextBox carpeta = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        readonly Button cambiar = Boton("Cambiar…");
        readonly Button descargar = Boton("Descargar");
        readonly Button convertir = Boton("Pasar a MP3 videos que ya tengo…");
        readonly Button cancelar = Boton("Cancelar");
        readonly Button abrir = Boton("Abrir carpeta");
        readonly ProgressBar barra = new ProgressBar { Dock = DockStyle.Fill, Height = 22 };
        readonly Label estado = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Height = 24, UseMnemonic = false };
        readonly ListBox historial = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        readonly string archivoCarpeta = Path.Combine(Motor.Dir, "carpeta.txt");

        CancellationTokenSource trabajo;
        bool cerrarAlTerminar;

        static Button Boton(string t)
        {
            return new Button { Text = t, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 3, 8, 3) };
        }

        public Ventana()
        {
            Text = "Descargador de listas";
            Font = new Font("Segoe UI", 10f);
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(720, 540);
            MinimumSize = new Size(640, 480);

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(14) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 7; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            descargar.Font = new Font(Font, FontStyle.Bold);
            foreach (Control c in new Control[] { enlace, carpeta }) c.Margin = new Padding(3, 7, 3, 3);

            t.Controls.Add(Etiqueta("Enlace:"), 0, 0); t.Controls.Add(enlace, 1, 0); t.Controls.Add(pegar, 2, 0);
            t.Controls.Add(lista, 1, 1);
            t.Controls.Add(Etiqueta("Formato:"), 0, 2); t.Controls.Add(Fila(video, mp3, calidad), 1, 2);
            t.Controls.Add(Etiqueta("Guardar en:"), 0, 3); t.Controls.Add(carpeta, 1, 3); t.Controls.Add(cambiar, 2, 3);
            var botones = Fila(descargar, cancelar, abrir, convertir);
            botones.Margin = new Padding(0, 10, 0, 10);
            Ancho(t, botones, 4); Ancho(t, barra, 5); Ancho(t, estado, 6); Ancho(t, historial, 7);
            t.SetColumnSpan(t.GetControlFromPosition(1, 2), 2);
            Controls.Add(t);

            carpeta.Text = CarpetaInicial();
            LlenarCalidad();
            estado.Text = "Pega el enlace de una lista o de un video de YouTube.";
            cancelar.Enabled = false;
            AcceptButton = descargar;

            mp3.CheckedChanged += (s, e) => LlenarCalidad();
            pegar.Click += (s, e) => { if (Clipboard.ContainsText()) enlace.Text = Clipboard.GetText().Trim(); };
            // Las «mezclas» de YouTube (list=RD…) son casi infinitas: por omisión se baja solo el video.
            enlace.TextChanged += (s, e) => lista.Checked = !Regex.IsMatch(enlace.Text, "[?&]list=RD");
            cambiar.Click += (s, e) => ElegirCarpeta();
            abrir.Click += (s, e) => AbrirCarpeta();
            cancelar.Click += (s, e) => { cancelar.Enabled = false; estado.Text = "Cancelando…"; Cancelar(); };
            descargar.Click += (s, e) => AlDescargar();
            convertir.Click += (s, e) => AlConvertir();
            FormClosing += (s, e) =>
            {
                if (trabajo == null) return;
                e.Cancel = true;
                if (cerrarAlTerminar || MessageBox.Show(this, "Hay un trabajo en curso. ¿Cancelarlo y salir?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                cerrarAlTerminar = true;
                if (trabajo == null) BeginInvoke((Action)Close); else Cancelar();
            };
        }

        static Label Etiqueta(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(3, 9, 6, 3) }; }

        static FlowLayoutPanel Fila(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0) };
            foreach (var c in cs) if (!(c is Button)) c.Margin = new Padding(3, c is ComboBox ? 5 : 7, 10, 3);
            f.Controls.AddRange(cs);
            return f;
        }

        static void Ancho(TableLayoutPanel t, Control c, int fila) { t.Controls.Add(c, 0, fila); t.SetColumnSpan(c, 3); }

        void LlenarCalidad()
        {
            calidad.Items.Clear();
            calidad.Items.AddRange(mp3.Checked
                ? new object[] { "Buena (192 kbps)", "Máxima (320 kbps)", "Liviana (128 kbps)" }
                : new object[] { "Full HD (1080p)", "HD (720p)", "Normal (480p)", "Liviana (360p)", "Máxima (hasta 4K/8K)" });
            calidad.SelectedIndex = 0;
        }

        string CarpetaInicial()
        {
            try
            {
                string c = File.ReadAllText(archivoCarpeta).Trim();
                if (Directory.Exists(c)) return c;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "YouTube");
        }

        void ElegirCarpeta()
        {
            using (var d = new FolderBrowserDialog { Description = "¿Dónde guardar los archivos?", SelectedPath = carpeta.Text })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                carpeta.Text = d.SelectedPath;
                try { Directory.CreateDirectory(Motor.Dir); File.WriteAllText(archivoCarpeta, d.SelectedPath); }
                catch (IOException) { }
            }
        }

        void AbrirCarpeta()
        {
            try
            {
                Directory.CreateDirectory(carpeta.Text);
                Process.Start(new ProcessStartInfo(carpeta.Text) { UseShellExecute = true });
            }
            catch (Exception ex) { Avisar(ex.Message); }
        }

        void Avisar(string m) { MessageBox.Show(this, m, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        void AlDescargar()
        {
            string u = enlace.Text.Trim();
            if (u.StartsWith("www.") || u.StartsWith("youtu")) u = "https://" + u;
            Uri uri;
            if (!Uri.TryCreate(u, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                Avisar("Pega primero el enlace de una lista o de un video de YouTube.");
                enlace.Focus();
                return;
            }
            // Un video suelto no debe quedar dentro de una carpeta «Lista».
            bool videoSuelto = Regex.IsMatch(u, @"youtu\.be/|[?&]v=|/shorts/") && !Regex.IsMatch(u, "[?&]list=");
            var o = new Opciones
            {
                Enlace = u, Carpeta = carpeta.Text, Lista = lista.Checked && !videoSuelto, Mp3 = mp3.Checked,
                Altura = mp3.Checked ? 0 : Alturas[calidad.SelectedIndex],
                Kbps = mp3.Checked ? Kbps[calidad.SelectedIndex] : 0
            };
            Trabajar(m => { m.PrepararComponentes(true); return m.Descargar(o); });
        }

        void AlConvertir()
        {
            string[] archivos;
            using (var d = new OpenFileDialog
            {
                Multiselect = true, Title = "Elige los videos que quieres pasar a MP3",
                Filter = "Video y audio|*.mp4;*.mkv;*.webm;*.avi;*.mov;*.wmv;*.flv;*.m4v;*.mpg;*.mpeg;*.3gp;*.m4a;*.opus;*.ogg;*.wav;*.flac;*.aac;*.wma|Todos los archivos|*.*"
            })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                archivos = d.FileNames;
            }
            int k = mp3.Checked ? Kbps[calidad.SelectedIndex] : 192;
            string destino = carpeta.Text;
            Trabajar(m => { m.PrepararComponentes(false); return m.Convertir(archivos, destino, k); });
        }

        void Cancelar()
        {
            var t = trabajo;
            if (t != null) Task.Run(() => t.Cancel());
        }

        async void Trabajar(Func<Motor, Resultado> tarea)
        {
            var cts = trabajo = new CancellationTokenSource();
            Ocupado(true);
            historial.Items.Clear();
            var motor = new Motor(
                s => EnVentana(() => { if (!cts.IsCancellationRequested) estado.Text = s; }),
                p => EnVentana(() => Avance(p)),
                s => EnVentana(() => { historial.Items.Add(s); historial.TopIndex = historial.Items.Count - 1; }),
                cts.Token);
            string final;
            try
            {
                var r = await Task.Run(() => tarea(motor));
                final = r.Listos == 1 ? "Listo: 1 archivo guardado" : "Listo: " + r.Listos + " archivos guardados";
                if (r.Errores.Count > 0)
                    final = (r.Listos == 0 ? "No se guardó ningún archivo" : final) + ". Fallaron " + r.Errores.Count + " (detalle abajo)";
                final += ".";
            }
            catch (OperationCanceledException) { final = "Cancelado. Lo que ya estaba terminado quedó guardado."; }
            catch (WebException ex) { final = "No se pudo bajar un componente. Revisa tu internet."; historial.Items.Add("✖ " + ex.Message); }
            catch (Exception ex) { final = "Ocurrió un error (detalle abajo)."; historial.Items.Add("✖ " + ex.Message); }
            trabajo = null;
            cts.Cancel();   // descarta mensajes atrasados que aún estén en cola
            Avance(0);
            estado.Text = final;
            Ocupado(false);
            if (cerrarAlTerminar) Close();
        }

        void EnVentana(Action a)
        {
            try { if (IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void Avance(double p)
        {
            if (trabajo == null) p = 0;
            barra.Style = p < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            if (p >= 0) barra.Value = Math.Max(0, Math.Min(100, (int)p));
        }

        void Ocupado(bool si)
        {
            foreach (Control c in new Control[] { enlace, pegar, lista, video, mp3, calidad, cambiar, descargar, convertir })
                c.Enabled = !si;
            cancelar.Enabled = si;
        }
    }
}
