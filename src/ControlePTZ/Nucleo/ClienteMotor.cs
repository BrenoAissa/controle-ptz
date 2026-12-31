using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using ControlePTZ.Motor;

namespace ControlePTZ.Nucleo
{
    /// <summary>Liga o motor em outro processo e o troca se ele morrer ou se calar.</summary>
    public sealed class ClienteMotor : IDisposable
    {
        public const string Argumento = "--motor";
        /// <summary>Com a câmera em uso, 3 segundos de silêncio são travamento. Abrindo a câmera, o motor avisa e ganha mais tempo.</summary>
        private const int CaladoDemais = 3000, AbrindoCamera = 17000;

        private sealed class Ligacao
        {
            public Process Processo;
            public readonly BlockingCollection<string> Fila = new BlockingCollection<string>();
            public long OuvidoEm;
        }

        private readonly string _exe;
        private readonly Action<Evento> _receber;
        private readonly Action<string> _registrar;
        private readonly Stopwatch _relogio = Stopwatch.StartNew();
        private Ligacao _atual;
        private bool _fechado;

        /// <param name="receber">Chamado de outra thread.</param>
        public ClienteMotor(string exe, Action<Evento> receber, Action<string> registrar)
        {
            _exe = exe;
            _receber = receber;
            _registrar = registrar;
            Ligar();
        }

        public int Pid => _atual.Processo.Id;

        public void Mandar(Pedido pedido) => _atual.Fila.Add(Json.Escrever(pedido));

        /// <summary>Precisa ser chamado algumas vezes por segundo.</summary>
        public void Vigiar()
        {
            if (_fechado) return;
            bool morreu = _atual.Processo.HasExited;
            if (!morreu && _relogio.ElapsedMilliseconds - Interlocked.Read(ref _atual.OuvidoEm) < CaladoDemais) return;
            _registrar(morreu ? $"O motor fechou sozinho (código {_atual.Processo.ExitCode}). Ligando outro." : "O motor parou de responder. Ligando outro.");
            Desligar(_atual, esperar: false);
            Ligar();
            _receber(new Evento { Tipo = "reinicio" });
        }

        public void Dispose()
        {
            if (_fechado) return;
            _fechado = true;
            Desligar(_atual, esperar: true);
        }

        private void Ligar()
        {
            var processo = Process.Start(new ProcessStartInfo(_exe, Argumento)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
            });
            var ligacao = new Ligacao { Processo = processo, OuvidoEm = _relogio.ElapsedMilliseconds + 2000 };
            _atual = ligacao;
            processo.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _registrar("motor: " + e.Data); };
            processo.BeginErrorReadLine();
            new Thread(() => Ouvir(ligacao)) { IsBackground = true, Name = "Ouvir motor" }.Start();
            new Thread(() => Escrever(ligacao)) { IsBackground = true, Name = "Falar com motor" }.Start();
        }

        private void Ouvir(Ligacao ligacao)
        {
            try
            {
                for (string linha; (linha = ligacao.Processo.StandardOutput.ReadLine()) != null;)
                {
                    Interlocked.Exchange(ref ligacao.OuvidoEm, _relogio.ElapsedMilliseconds);
                    if (ligacao != _atual || _fechado) return;
                    Evento evento = Json.Ler<Evento>(linha);
                    if (evento.Tipo == "demora") Interlocked.Add(ref ligacao.OuvidoEm, AbrindoCamera);
                    else _receber(evento);
                }
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException || e is ArgumentException)
            {
                _registrar("A conversa com o motor caiu: " + e.Message);
            }
        }

        /// <summary>Em UTF-8 e fora da thread das teclas: um motor congelado não pode congelar o painel.</summary>
        private static void Escrever(Ligacao ligacao)
        {
            try
            {
                using (var saida = new StreamWriter(ligacao.Processo.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true })
                    foreach (string linha in ligacao.Fila.GetConsumingEnumerable()) saida.WriteLine(linha);
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is InvalidOperationException) { }
        }

        private static void Desligar(Ligacao ligacao, bool esperar)
        {
            ligacao.Fila.CompleteAdding();
            try
            {
                if (esperar && ligacao.Processo.WaitForExit(1500)) return;
                if (!ligacao.Processo.HasExited) ligacao.Processo.Kill();
            }
            catch (Exception e) when (e is Win32Exception || e is InvalidOperationException) { }
        }
    }
}
