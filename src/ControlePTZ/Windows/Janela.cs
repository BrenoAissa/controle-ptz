using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ControlePTZ.Windows
{
    public sealed class LugarDaJanela
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Largura { get; set; }
        public int Altura { get; set; }
        public bool Cheia { get; set; }
        /// <summary>A janela estava no modo compacto, que tem o próprio lugar.</summary>
        public bool Compacta { get; set; }
        public LugarDaJanela Pequena { get; set; }
    }

    /// <summary>A janela só mostra: quem decide é a <see cref="Central"/>, em outra thread.</summary>
    internal sealed class Janela : Form
    {
        private const int LarguraPadrao = 430, AlturaPadrao = 830, LarguraMinima = 300, AlturaMinima = 330;
        /// <summary>No modo compacto, a medida é a do miolo, sem a moldura.</summary>
        private const int LarguraCompacta = 300, AlturaCompacta = 200, MenorLarguraCompacta = 220, MenorAlturaCompacta = 150;

        public static readonly uint MensagemMostrar = Nativo.RegisterWindowMessage("ControlePTZ.Mostrar");

        private readonly Regente _regente;
        private readonly GanchoTeclado _gancho;
        private readonly Armazem _armazem;
        private readonly Registro _registro;
        private readonly string _pastaLocal;
        private Tema _tema = Tema.DoWindows();
        private WebView2 _tela;
        private bool _prontaParaReceber;
        private string _pendente;
        private int _agendado, _quedas;
        private volatile EstadoPainel _estado = new EstadoPainel { Modo = true };
        private LugarDaJanela _lugar;
        private bool _compacta;

        public Janela(Regente regente, GanchoTeclado gancho, Armazem armazem, Registro registro, string pastaLocal)
        {
            _regente = regente;
            _gancho = gancho;
            _armazem = armazem;
            _registro = registro;
            _pastaLocal = pastaLocal;

            Text = "Controle PTZ " + Regente.Versao;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = false;
            using (Stream icone = Recurso("icone.ico")) Icon = new Icon(icone);
            StartPosition = FormStartPosition.Manual;
            LugarDaJanela guardado = armazem.Ler<LugarDaJanela>("janela");
            _lugar = guardado ?? new LugarDaJanela();
            _compacta = _lugar.Compacta;
            MinimumSize = MenorTamanho;
            Arrumar(_compacta ? _lugar.Pequena : guardado);
            _regente.Mudou += AoMudar;
        }

        private double Escala => (IsHandleCreated ? DeviceDpi : Nativo.GetDpiForSystem()) / 96.0;
        private Size Ampliar(int largura, int altura) => new Size((int)(largura * Escala), (int)(altura * Escala));
        private Size MenorTamanho => _compacta ? SizeFromClientSize(Ampliar(MenorLarguraCompacta, MenorAlturaCompacta)) : Ampliar(LarguraMinima, AlturaMinima);

        /// <summary>Troca entre o painel inteiro e o compacto. Cada um volta para onde a pessoa o deixou.</summary>
        internal void Encolher(bool compacta)
        {
            if (compacta == _compacta) return;
            AnotarLugar();
            Rectangle antes = Bounds;
            _compacta = compacta;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            MinimumSize = MenorTamanho;
            Size pequena = SizeFromClientSize(Ampliar(LarguraCompacta, AlturaCompacta));
            Arrumar(!compacta ? _lugar : _lugar.Pequena
                ?? new LugarDaJanela { X = antes.Right - pequena.Width, Y = antes.Top, Largura = pequena.Width, Altura = pequena.Height });
        }

        private void AnotarLugar()
        {
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var agora = new LugarDaJanela { X = r.X, Y = r.Y, Largura = r.Width, Altura = r.Height, Cheia = WindowState == FormWindowState.Maximized };
            if (_compacta) _lugar.Pequena = agora;
            else
            {
                agora.Pequena = _lugar.Pequena;
                _lugar = agora;
            }
            _lugar.Compacta = _compacta;
        }

        internal void GuardarLugar()
        {
            AnotarLugar();
            _armazem.Gravar("janela", _lugar);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Vestir();
        }

        /// <summary>Usa o tema e a cor de destaque do Windows, na abertura e quando a pessoa troca.</summary>
        private void Vestir()
        {
            _tema = Tema.DoWindows();
            BackColor = _tema.Fundo;
            Nativo.PintarBarra(Handle, _tema.Escuro, _tema.Fundo);
            if (!_prontaParaReceber) return;
            _tela.DefaultBackgroundColor = _tema.Fundo;
            _tela.CoreWebView2.ExecuteScriptAsync($"vestir('{_tema.DestaqueNoClaro}','{_tema.DestaqueNoEscuro}')");
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            await AbrirTela();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            try { GuardarLugar(); }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { _registro.Escrever("Não guardei o lugar da janela: " + x.Message); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)MensagemMostrar)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                return;
            }
            if (m.Msg == Nativo.MensagemDpiMudou)
            {
                var r = (Nativo.Retangulo)Marshal.PtrToStructure(m.LParam, typeof(Nativo.Retangulo));
                const uint semMudarOrdem = 0x4, semAtivar = 0x10;
                Nativo.SetWindowPos(Handle, IntPtr.Zero, r.Esquerda, r.Topo, r.Direita - r.Esquerda, r.Base - r.Topo, semMudarOrdem | semAtivar);
            }
            base.WndProc(ref m);
            if (m.Msg == Nativo.MensagemAjusteMudou && m.LParam != IntPtr.Zero && Marshal.PtrToStringAuto(m.LParam) == "ImmersiveColorSet") Vestir();
        }

        public static Stream Recurso(string nome) => Assembly.GetExecutingAssembly().GetManifestResourceStream(nome);

        /// <summary>Volta para onde estava, desde que ainda exista um monitor ali.</summary>
        private void Arrumar(LugarDaJanela lugar)
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            if (lugar != null)
            {
                var antes = new Rectangle(lugar.X, lugar.Y, Math.Max(lugar.Largura, MinimumSize.Width), Math.Max(lugar.Altura, MinimumSize.Height));
                var barra = new Rectangle(antes.X + 40, antes.Y, Math.Max(40, antes.Width - 200), 30);
                if (Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, barra).Width > 60 && Rectangle.Intersect(s.WorkingArea, barra).Height > 10))
                {
                    Bounds = antes;
                    if (lugar.Cheia) WindowState = FormWindowState.Maximized;
                    return;
                }
            }
            Size padrao = _compacta ? SizeFromClientSize(Ampliar(LarguraCompacta, AlturaCompacta)) : Ampliar(LarguraPadrao, AlturaPadrao);
            int largura = Math.Min(area.Width, padrao.Width), altura = Math.Min(area.Height, padrao.Height);
            Bounds = new Rectangle(area.Right - largura, area.Top + (area.Height - altura) / 2, largura, altura);
        }

        // ---------- tela ----------

        private async Task AbrirTela()
        {
            _prontaParaReceber = false;
            try
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(ExtrairCarregador());
                CoreWebView2Environment ambiente = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_pastaLocal, "tela"));
                _tela = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = _tema.Fundo };
                Controls.Add(_tela);
                await _tela.EnsureCoreWebView2Async(ambiente);

                CoreWebView2 web = _tela.CoreWebView2;
                web.Settings.AreDevToolsEnabled = false;
                web.Settings.AreDefaultContextMenusEnabled = false;
                web.Settings.AreBrowserAcceleratorKeysEnabled = false;
                web.Settings.IsZoomControlEnabled = false;
                web.Settings.IsPinchZoomEnabled = false;
                web.Settings.IsSwipeNavigationEnabled = false;
                web.Settings.IsStatusBarEnabled = false;
                web.Settings.IsGeneralAutofillEnabled = false;
                web.NewWindowRequested += (s, e) => e.Handled = true;
                web.WebMessageReceived += (s, e) => AoTocar(e.WebMessageAsJson);
                web.ProcessFailed += AoCair;
                using (var leitor = new StreamReader(Recurso("painel.html"))) web.NavigateToString(leitor.ReadToEnd());
            }
            catch (WebView2RuntimeNotFoundException)
            {
                Explicar("Falta o WebView2, uma parte do Windows que desenha esta tela.\n\nAbra o Windows Update, instale as atualizações e tente de novo.");
            }
            catch (Exception e) when (e is COMException || e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                _registro.Escrever("A tela não abriu: " + e);
                Explicar("A tela não abriu.\n\n" + e.Message);
            }
        }

        private void Explicar(string texto)
        {
            Controls.Clear();
            Controls.Add(new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(24), ForeColor = _tema.Texto,
                Font = new Font("Segoe UI", 11), Text = texto + "\n\nO teclado numérico e as setas continuam funcionando com a câmera."
            });
        }

        /// <summary>O WebView2 traz uma DLL nativa, e o Windows só carrega DLL nativa de um arquivo no disco.</summary>
        private string ExtrairCarregador()
        {
            string pasta = Path.Combine(_pastaLocal, "nativo", Regente.Versao);
            string arquivo = Path.Combine(pasta, "WebView2Loader.dll");
            using (Stream origem = Recurso("nativo.WebView2Loader.dll"))
            {
                if (File.Exists(arquivo) && new FileInfo(arquivo).Length == origem.Length) return pasta;
                Directory.CreateDirectory(pasta);
                using (FileStream destino = File.Create(arquivo)) origem.CopyTo(destino);
            }
            return pasta;
        }

        private async void AoCair(object quem, CoreWebView2ProcessFailedEventArgs e)
        {
            if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited
                && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited
                && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) return;
            _registro.Escrever("A tela caiu: " + e.ProcessFailedKind);
            if (++_quedas > 5) { Explicar("A tela parou de abrir. Feche e abra o Controle PTZ."); return; }
            await Task.Delay(300);
            if (IsDisposed) return;
            WebView2 velha = _tela;
            Controls.Clear();
            velha?.Dispose();
            await AbrirTela();
        }

        internal void AoMudar(EstadoPainel estado, string json)
        {
            _estado = estado;
            Interlocked.Exchange(ref _pendente, json);
            if (Interlocked.Exchange(ref _agendado, 1) == 1 || !IsHandleCreated) { if (!IsHandleCreated) _agendado = 0; return; }
            try { BeginInvoke((Action)Atualizar); }
            catch (InvalidOperationException) { _agendado = 0; }
        }

        /// <summary>Vale o estado de agora, e não o que pediu a atualização: outros podem ter chegado com a janela ocupada.</summary>
        private void Atualizar()
        {
            _agendado = 0;
            EstadoPainel agora = _estado;
            bool fixa = agora.Fixa || agora.Compacto;
            Encolher(agora.Compacto);
            if (TopMost != fixa) TopMost = fixa;
            Mostrar();
        }

        private void Mostrar()
        {
            if (!_prontaParaReceber) return;
            string json = Interlocked.Exchange(ref _pendente, null);
            if (json != null) _tela.CoreWebView2.PostWebMessageAsJson(json);
        }

        /// <summary>As capturas viajam fora do estado, que é mandado muitas vezes por segundo.</summary>
        private void MandarFoto(string qual)
        {
            byte[] foto = _armazem.LerFoto(qual);
            if (foto != null) _tela.CoreWebView2.PostWebMessageAsJson(Json.Escrever(new { Foto = qual, Dados = "data:image/jpeg;base64," + Convert.ToBase64String(foto) }));
        }

        private void AoTocar(string mensagem)
        {
            AcaoPainel acao = Json.Ler<AcaoPainel>(mensagem);
            switch (acao.A)
            {
                case "pronta":
                    _prontaParaReceber = true;
                    Vestir();
                    _regente.Repetir();
                    break;
                case "modo":
                    if (_gancho == null) _regente.Postar(c => c.DefinirModo(!_estado.Modo));
                    else if (!Nativo.ApertarNumLock()) _registro.Escrever("O Windows recusou o Num Lock do painel.");
                    break;
                case "digitando":
                    if (_gancho != null) _gancho.Digitando = acao.D;
                    break;
                case "foto": MandarFoto(acao.V); break;
                case "baixar":
                    try { Process.Start(new ProcessStartInfo(VersaoNova.Pagina) { UseShellExecute = true })?.Dispose(); }
                    catch (Win32Exception e) { _registro.Escrever("Não abri o navegador: " + e.Message); }
                    break;
                case "copiar":
                    try { Clipboard.SetDataObject(acao.V ?? "", true, 10, 100); }
                    catch (ExternalException e) { _registro.Escrever("Não copiei: " + e.Message); }
                    break;
                default: _regente.Postar(c => c.Acao(acao)); break;
            }
        }
    }
}
