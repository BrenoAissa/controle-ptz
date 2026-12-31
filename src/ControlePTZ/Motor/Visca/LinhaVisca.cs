using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Net.Sockets;

namespace ControlePTZ.Motor.Visca
{
    /// <summary>
    /// Conversa VISCA por rede ou por cabo serial. Descobre sozinha qual das formas usuais a câmera entende.
    /// </summary>
    public sealed class LinhaVisca : IDisposable
    {
        /// <summary>Portas usuais. A 1259 é a padrão nos manuais da Zowietek e da FoMaKo.</summary>
        private static readonly int[] PortasUdp = { 1259 }, PortasTcp = { 5678, 1259 };
        private const int PortaSony = 52381;
        private static readonly byte[] Versao = { 0x81, 0x09, 0x00, 0x02, 0xFF };

        private readonly ITransporte _transporte;
        private readonly int _espera;
        private readonly List<byte> _entrada = new List<byte>();

        private LinhaVisca(ITransporte transporte, string descricao, int espera)
        {
            _transporte = transporte;
            Descricao = descricao;
            _espera = espera;
        }

        public string Descricao { get; }
        /// <summary>Qual das formas usuais a câmera entendeu, para o relatório do teste.</summary>
        public string Forma => _transporte.ToString();

        /// <param name="porta">Zero para tentar as portas usuais.</param>
        public static LinhaVisca PelaRede(string endereco, int porta, int espera)
        {
            var tentativas = new List<Func<ITransporte>>();
            if (porta != 0)
            {
                tentativas.Add(() => new Tcp(endereco, porta, espera));
                tentativas.Add(() => new Udp(endereco, porta, false));
                tentativas.Add(() => new Udp(endereco, porta, true));
            }
            else
            {
                foreach (int p in PortasUdp) tentativas.Add(() => new Udp(endereco, p, false));
                foreach (int p in PortasTcp) tentativas.Add(() => new Tcp(endereco, p, espera));
                tentativas.Add(() => new Udp(endereco, PortaSony, true));
            }
            return Tentar(tentativas, "VISCA em " + endereco, espera)
                ?? throw new CameraException($"A câmera não respondeu em {endereco}. Confira o cabo de rede, o IP e se o VISCA está ligado no menu dela.");
        }

        /// <param name="velocidade">Zero para tentar as velocidades usuais.</param>
        public static LinhaVisca PeloCaboSerial(string porta, int velocidade, int espera)
        {
            int[] velocidades = velocidade != 0 ? new[] { velocidade } : new[] { 9600, 115200, 4800, 2400 };
            return Tentar(velocidades.Select(v => (Func<ITransporte>)(() => new Serial(porta, v))), "VISCA na " + porta, espera)
                ?? throw new CameraException($"A câmera não respondeu na porta {porta}. Confira o cabo e se outro programa está usando a porta.");
        }

        private static LinhaVisca Tentar(IEnumerable<Func<ITransporte>> tentativas, string descricao, int espera)
        {
            foreach (Func<ITransporte> abrir in tentativas)
            {
                ITransporte transporte = null;
                try
                {
                    transporte = abrir();
                    var linha = new LinhaVisca(transporte, descricao, espera);
                    if (linha.Conversar(Versao, out _) != Resposta.Silencio) return linha;
                }
                catch (Exception e) when (e is CameraException || e is ArgumentException || EhFalhaDeLinha(e)) { }
                transporte?.Dispose();
            }
            return null;
        }

        public enum Resposta { Silencio, Aceito, Dados, Recusado }

        /// <summary>Manda sem esperar: usado no movimento, que não pode atrasar.</summary>
        public void Mandar(params byte[] pacote)
        {
            Protegido(() =>
            {
                Descartar();
                _transporte.Enviar(pacote);
                return true;
            });
        }

        /// <summary>Manda e espera a câmera dizer se entendeu.</summary>
        public Resposta MandarEConfirmar(params byte[] pacote) => Conversar(pacote, out _);

        /// <returns>Os bytes de dados da resposta ou nulo se a câmera não respondeu.</returns>
        public byte[] Perguntar(params byte[] pacote) => Conversar(pacote, out byte[] dados) == Resposta.Dados ? dados : null;

        private Resposta Conversar(byte[] pacote, out byte[] dados)
        {
            byte[] recebidos = null;
            bool consulta = pacote[1] == 0x09;
            Resposta resposta = Protegido(() =>
            {
                Descartar();
                _transporte.Enviar(pacote);
                int limite = Environment.TickCount + _espera;
                while (true)
                {
                    byte[] r = Proximo(limite - Environment.TickCount);
                    if (r == null) return Resposta.Silencio;
                    if (r.Length < 3) continue;
                    int tipo = r[1] >> 4;
                    if (tipo == 6) return Resposta.Recusado;
                    if (tipo == 5 && r.Length > 3 && consulta) { recebidos = r.Skip(2).Take(r.Length - 3).ToArray(); return Resposta.Dados; }
                    if ((tipo == 4 || tipo == 5) && !consulta) return Resposta.Aceito;
                }
            });
            dados = recebidos;
            return resposta;
        }

        /// <summary>Próxima mensagem terminada em FF.</summary>
        private byte[] Proximo(int espera)
        {
            int limite = Environment.TickCount + Math.Max(0, espera);
            while (true)
            {
                int fim = _entrada.IndexOf(0xFF);
                if (fim >= 0)
                {
                    byte[] mensagem = _entrada.Take(fim + 1).ToArray();
                    _entrada.RemoveRange(0, fim + 1);
                    return mensagem;
                }
                int falta = limite - Environment.TickCount;
                byte[] chegou = falta > 0 ? _transporte.Receber(falta) : null;
                if (chegou == null) return null;
                _entrada.AddRange(chegou);
            }
        }

        private void Descartar()
        {
            while (_transporte.Receber(0) != null) { }
            _entrada.Clear();
        }

        private T Protegido<T>(Func<T> acao)
        {
            try { return acao(); }
            catch (Exception e) when (EhFalhaDeLinha(e))
            {
                throw new CameraException($"A conversa com a câmera caiu ({Descricao}): {e.Message}");
            }
        }

        private static bool EhFalhaDeLinha(Exception e) => e is SocketException || e is System.IO.IOException
            || e is InvalidOperationException || e is TimeoutException || e is UnauthorizedAccessException;

        public void Dispose() => _transporte.Dispose();

        private interface ITransporte : IDisposable
        {
            void Enviar(byte[] pacote);
            /// <returns>Os bytes que chegaram ou nulo se nada chegou no tempo.</returns>
            byte[] Receber(int espera);
        }

        private sealed class Tcp : ITransporte
        {
            private readonly TcpClient _cliente = new TcpClient { NoDelay = true };

            public Tcp(string endereco, int porta, int espera)
            {
                IAsyncResult tentativa = _cliente.BeginConnect(endereco, porta, null, null);
                if (tentativa.AsyncWaitHandle.WaitOne(espera) && _cliente.Connected) { _cliente.EndConnect(tentativa); return; }
                _cliente.Close();
                throw new SocketException((int)SocketError.TimedOut);
            }

            public override string ToString() => "TCP " + ((System.Net.IPEndPoint)_cliente.Client.RemoteEndPoint).Port;

            public void Enviar(byte[] pacote) => _cliente.Client.Send(pacote);

            public byte[] Receber(int espera)
            {
                if (!_cliente.Client.Poll(espera * 1000, SelectMode.SelectRead)) return null;
                var dados = new byte[256];
                int n = _cliente.Client.Receive(dados);
                if (n == 0) throw new SocketException((int)SocketError.ConnectionReset);
                return dados.Take(n).ToArray();
            }

            public void Dispose() => _cliente.Close();
        }

        private sealed class Udp : ITransporte
        {
            private const int CabecalhoSony = 8;
            private readonly UdpClient _cliente;
            private readonly bool _comCabecalho;
            private uint _sequencia;

            public Udp(string endereco, int porta, bool comCabecalho)
            {
                _comCabecalho = comCabecalho;
                _cliente = new UdpClient(endereco, porta);
                if (comCabecalho) _cliente.Send(new byte[] { 0x02, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0x01 }, 9);
            }

            public override string ToString() => $"UDP {((System.Net.IPEndPoint)_cliente.Client.RemoteEndPoint).Port}{(_comCabecalho ? " com cabeçalho Sony" : "")}";

            public void Enviar(byte[] pacote)
            {
                if (_comCabecalho)
                {
                    uint s = ++_sequencia;
                    pacote = new byte[]
                    {
                        0x01, (byte)(pacote[1] == 0x09 ? 0x10 : 0x00), 0, (byte)pacote.Length,
                        (byte)(s >> 24), (byte)(s >> 16), (byte)(s >> 8), (byte)s
                    }.Concat(pacote).ToArray();
                }
                _cliente.Send(pacote, pacote.Length);
            }

            public byte[] Receber(int espera)
            {
                if (!_cliente.Client.Poll(espera * 1000, SelectMode.SelectRead)) return null;
                var de = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                byte[] dados = _cliente.Receive(ref de);
                return _comCabecalho ? dados.Skip(CabecalhoSony).ToArray() : dados;
            }

            public void Dispose() => _cliente.Close();
        }

        private sealed class Serial : ITransporte
        {
            private readonly SerialPort _porta;

            public Serial(string porta, int velocidade)
            {
                _porta = new SerialPort(porta, velocidade, Parity.None, 8, StopBits.One) { DtrEnable = true, RtsEnable = true, WriteTimeout = 300 };
                _porta.Open();
            }

            public override string ToString() => _porta.BaudRate + " bps";

            public void Enviar(byte[] pacote) => _porta.Write(pacote, 0, pacote.Length);

            public byte[] Receber(int espera)
            {
                int limite = Environment.TickCount + espera;
                while (_porta.BytesToRead == 0)
                {
                    if (Environment.TickCount - limite >= 0) return null;
                    System.Threading.Thread.Sleep(5);
                }
                var dados = new byte[_porta.BytesToRead];
                int n = _porta.Read(dados, 0, dados.Length);
                return dados.Take(n).ToArray();
            }

            public void Dispose() => _porta.Dispose();
        }
    }
}
