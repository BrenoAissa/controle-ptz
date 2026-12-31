using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using ControlePTZ.Nucleo;
using Microsoft.Win32;

namespace ControlePTZ.Windows
{
    /// <summary>
    /// Escuta o teclado inteiro do Windows em uma thread só dela. Aqui não se faz nada demorado:
    /// se a resposta atrasa, o Windows desliga o gancho sem avisar.
    /// </summary>
    internal sealed class GanchoTeclado : IDisposable
    {
        private const int Passo = 40;
        private const int PassosParaOlharAFrente = 1000 / Passo, PassosParaReinstalar = 5000 / Passo;

        private readonly Action<Action<Central>> _postar;
        private readonly Action<string> _registrar;
        private readonly CapturaTeclas _captura;
        private readonly Nativo.FuncaoGancho _aoTeclar;
        private readonly Nativo.FuncaoEvento _aoTrocarDesktop;
        private readonly uint _meuProcesso = (uint)Process.GetCurrentProcess().Id;
        private readonly bool _souElevado;
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _pronto = new ManualResetEventSlim();
        private ApplicationContext _contexto;
        private IntPtr _gancho, _ganchoDesktop;
        private bool? _aceso;
        private bool _barrado;
        private int _passos;

        public GanchoTeclado(Action<Action<Central>> postar, Action<string> registrar)
        {
            _postar = postar;
            _registrar = registrar;
            _souElevado = Nativo.Elevado(_meuProcesso);
            Stopwatch relogio = Stopwatch.StartNew();
            _captura = new CapturaTeclas(() => relogio.ElapsedMilliseconds);
            _aoTeclar = AoTeclar;
            _aoTrocarDesktop = (g, e, j, o, f, t, h) => Largar();
            _thread = new Thread(Rodar) { IsBackground = true, Name = "Teclado", Priority = ThreadPriority.Highest };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _pronto.Wait(3000);
        }

        /// <summary>Verdadeiro enquanto alguém escreve um nome no painel: aí as teclas são letras.</summary>
        public bool Digitando
        {
            set
            {
                if (_captura.Digitando == value) return;
                _captura.Digitando = value;
                if (value) Largar();
            }
        }

        public void Dispose()
        {
            _contexto?.ExitThread();
            _thread.Join(1000);
        }

        private void Rodar()
        {
            Reinstalar();
            _ganchoDesktop = Nativo.SetWinEventHook(Nativo.EventoTrocaDeDesktop, Nativo.EventoTrocaDeDesktop, IntPtr.Zero, _aoTrocarDesktop, 0, 0, 0);
            SessionSwitchEventHandler aoTrocarSessao = (s, e) => Largar();
            SystemEvents.SessionSwitch += aoTrocarSessao;
            using (var relogio = new System.Windows.Forms.Timer { Interval = Passo })
            {
                relogio.Tick += (s, e) => Conferir();
                Conferir();
                relogio.Start();
                _contexto = new ApplicationContext();
                _pronto.Set();
                Application.Run(_contexto);
            }
            SystemEvents.SessionSwitch -= aoTrocarSessao;
            Nativo.UnhookWinEvent(_ganchoDesktop);
            Nativo.UnhookWindowsHookEx(_gancho);
        }

        private IntPtr AoTeclar(int codigo, IntPtr mensagem, IntPtr dados)
        {
            if (codigo == 0)
            {
                var t = (Nativo.TeclaCrua)Marshal.PtrToStructure(dados, typeof(Nativo.TeclaCrua));
                // Programas de acesso remoto às vezes mandam só o código virtual.
                int fisica = (int)(t.Fisica != 0 ? t.Fisica : Nativo.MapVirtualKey(t.Virtual, 0));
                bool engolir = _captura.Processar(fisica, t.Estendida, t.Desceu, Nativo.AtalhoApertado, out EventoTecla evento);
                if (evento != null && evento.Tecla != Tecla.NumLock) _postar(c => c.Tecla(evento.Tecla, evento.Desceu));
                if (engolir) return (IntPtr)1;
            }
            return Nativo.CallNextHookEx(_gancho, codigo, mensagem, dados);
        }

        private void Conferir()
        {
            bool aceso = Nativo.NumLockAceso;
            if (aceso != _aceso)
            {
                _aceso = aceso;
                _captura.ModoCamera = aceso;
                _captura.SoltarTudo();
                _postar(c => c.DefinirModo(aceso));
            }
            foreach (EventoTecla solta in _captura.Vigiar()) _postar(c => c.Tecla(solta.Tecla, false));

            _passos++;
            if (_passos % PassosParaOlharAFrente == 0) OlharAFrente();
            if (_passos % PassosParaReinstalar == 0 && !_captura.Ocupada) Reinstalar();
        }

        private void OlharAFrente()
        {
            if (_souElevado) return;
            uint processo = Nativo.ProcessoDaFrente();
            bool barrado = processo != 0 && processo != _meuProcesso && Nativo.Elevado(processo);
            if (barrado == _barrado) return;
            _barrado = barrado;
            if (barrado) Largar();
            string nome = barrado ? NomeDo(processo) : null;
            _postar(c => c.DefinirAviso(barrado
                ? $"As teclas não chegam aqui: {nome} está aberto como administrador. Clique neste painel ou abra {nome} do jeito normal."
                : null));
        }

        private static string NomeDo(uint processo)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)processo))
                    return Regente.EhObs(p.ProcessName) ? "o OBS" : p.ProcessName;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return "o programa da frente"; }
        }

        /// <summary>O Windows remove um gancho lento sem avisar. Colocar outro de tempos em tempos resolve.</summary>
        private void Reinstalar()
        {
            IntPtr novo = Nativo.SetWindowsHookEx(Nativo.GanchoTecladoBaixoNivel, _aoTeclar, Nativo.GetModuleHandle(null), 0);
            if (novo == IntPtr.Zero)
            {
                _registrar("Não consegui escutar o teclado: erro " + Marshal.GetLastWin32Error());
                return;
            }
            if (_gancho != IntPtr.Zero) Nativo.UnhookWindowsHookEx(_gancho);
            _gancho = novo;
        }

        private void Largar()
        {
            _captura.SoltarTudo();
            _postar(c => c.SoltarTudo());
        }
    }
}
