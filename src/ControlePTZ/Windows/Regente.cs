using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ControlePTZ.Motor;
using ControlePTZ.Nucleo;

namespace ControlePTZ.Windows
{
    /// <summary>
    /// Roda a central em uma thread só dela. Se a janela engasgar, as teclas e a câmera continuam andando.
    /// </summary>
    internal sealed class Regente : IDisposable
    {
        private const int Passo = 20;

        private readonly BlockingCollection<Action> _fila = new BlockingCollection<Action>();
        private readonly Stopwatch _relogio = Stopwatch.StartNew();
        private readonly Registro _registro;
        private readonly Thread _thread;
        private readonly Central _central;
        private readonly ClienteMotor _cliente;
        private readonly ClienteObs _obs;
        private readonly bool _avisaVersao;
        private volatile bool _fim;
        private string _ultimo;

        /// <summary>Chamado da thread da central com o estado e o mesmo estado em JSON.</summary>
        public event Action<EstadoPainel, string> Mudou;

        /// <param name="avisaVersao">Perguntar na internet, ao abrir, se saiu uma versão mais nova.</param>
        public Regente(string pasta, Registro registro, bool avisaVersao = false)
        {
            _registro = registro;
            _avisaVersao = avisaVersao;
            _cliente = new ClienteMotor(Assembly.GetExecutingAssembly().Location, e => Enfileirar(() => Receber(e)), registro.Escrever);
            _obs = new ClienteObs(e => Enfileirar(() => _central.MudouOObs(e)), r => Enfileirar(() => _central.Escondeu(r)), (nome, foto) => Enfileirar(() => _central.Fotografou(nome, foto)), registro.Escrever, AbrirObs);
            _central = new Central(_cliente.Mandar, new Armazem(pasta), () => _relogio.ElapsedMilliseconds, _obs);
            _thread = new Thread(Rodar) { IsBackground = true, Name = "Central", Priority = ThreadPriority.AboveNormal };
        }

        public void Comecar()
        {
            _thread.Start();
            if (_avisaVersao) Task.Run(() => Tentar(PerguntarVersao));
        }

        private void PerguntarVersao()
        {
            string publicada = VersaoNova.Perguntar();
            if (VersaoNova.EMaisNova(publicada, Versao)) Enfileirar(() => _central.SaiuVersao(publicada));
        }

        /// <summary>Abrir um programa pode levar meio segundo, e a câmera não espera por isso.</summary>
        private void AbrirObs(bool pediram) => Task.Run(() => Tentar(() =>
        {
            string recado = ProgramaObs.Abrir(ProgramaObs.Lugares(), pediram);
            _registro.Escrever("Abrir o OBS: " + (recado ?? "certo"));
            if (recado != null) Enfileirar(() => _central.Avisar(recado));
        }));

        public void Postar(Action<Central> acao) => Enfileirar(() => acao(_central));

        /// <summary>Manda o estado inteiro de novo, para uma tela que acabou de abrir.</summary>
        public void Repetir() => Enfileirar(() => _ultimo = null);

        public void Dispose()
        {
            _fim = true;
            _thread.Join(1000);
            _obs.Dispose();
            _cliente.Dispose();
        }

        private void Enfileirar(Action acao) { if (!_fim) _fila.Add(acao); }

        private void Rodar()
        {
            Tentar(_central.Comecar);
            while (!_fim)
            {
                if (_fila.TryTake(out Action acao, Passo))
                    do Tentar(acao); while (_fila.TryTake(out acao));
                Tentar(_central.Tick);
                Tentar(_cliente.Vigiar);
                Tentar(Contar);
            }
            Tentar(_central.Encerrar);
        }

        private void Contar()
        {
            EstadoPainel estado = _central.Estado();
            string json = Json.Escrever(estado);
            if (json == _ultimo) return;
            _ultimo = json;
            Mudou?.Invoke(estado, json);
        }

        private void Receber(Evento e)
        {
            if (e.Tipo == "estado") RegistrarConexao(e.Estado);
            if (e.Tipo == "teste" && e.Certo)
            {
                e.Texto = Cabecalho() + "\n" + e.Texto;
                _registro.Escrever("Teste da câmera:\r\n" + e.Texto.Replace("\n", "\r\n"));
            }
            _central.Receber(e);
        }

        private string _conexao;

        private void RegistrarConexao(EstadoCamera c)
        {
            string conexao = c.Conectada ? $"Câmera conectada: {c.Nome} ({c.Chave}). Tem: {string.Join(", ", c.Tem)}" : "Sem câmera: " + c.Problema;
            if (conexao == _conexao) return;
            _conexao = conexao;
            _registro.Escrever(conexao);
        }

        public static string Versao => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        private static string Cabecalho() =>
            $"Controle PTZ {Versao}, {DateTime.Now:dd/MM/yyyy HH:mm}. Windows {Environment.OSVersion.Version}. "
            + (Process.GetProcesses().Any(p => EhObs(p.ProcessName)) ? "OBS aberto durante o teste." : "OBS fechado durante o teste.");

        public static bool EhObs(string programa) => new[] { "obs64", "obs32", "obs" }.Contains(programa.ToLowerInvariant());

        private void Tentar(Action acao)
        {
            try { acao(); }
            catch (Exception e) { _registro.Escrever("Erro: " + e); }
        }
    }
}
