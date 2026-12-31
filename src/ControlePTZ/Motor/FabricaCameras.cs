using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using ControlePTZ.Motor.Usb;
using ControlePTZ.Motor.Visca;

namespace ControlePTZ.Motor
{
    /// <summary>
    /// Acha as câmeras deste computador e abre pelo endereço:
    /// usb:caminho, rede:ip[:porta], serial:COM3[:velocidade] ou simulada.
    /// </summary>
    public sealed class FabricaCameras : IFabricaCameras
    {
        public const string Simulada = "simulada";
        public const string PedidoDeIp = "Digite o IP da câmera, como 192.168.1.100. A porta pode ficar vazia.";
        private const int EsperaVisca = 300;
        private static readonly Regex PortaSerial = new Regex(@"^(COM\d+)(?::(\d+))?$", RegexOptions.IgnoreCase);
        /// <summary>Só número de IP: procurar um nome na rede prende o motor por segundos.</summary>
        private static readonly Regex Rede = new Regex(@"^(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?$");

        private readonly Func<long> _relogio;

        public FabricaCameras(Func<long> relogio) => _relogio = relogio;

        public IList<CameraDisponivel> Listar()
        {
            var lista = DirectShow.Listar().Where(d => d.Fisica)
                .Select(d => new CameraDisponivel { Id = "usb:" + d.Caminho, Nome = d.Nome, Chave = d.Chave }).ToList();
            lista.AddRange(SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p)
                .Select(p => new CameraDisponivel { Id = "serial:" + p, Nome = "VISCA na " + p, Chave = "serial" }));
            lista.Add(new CameraDisponivel { Id = Simulada, Nome = "Câmera de treino", Chave = Simulada });
            return lista;
        }

        public ICamera Abrir(string id)
        {
            string[] partes = (id ?? "").Split(new[] { ':' }, 2);
            string endereco = partes.Length > 1 ? partes[1].Trim() : "";
            switch (partes[0])
            {
                case Simulada: return new CameraSimulada(_relogio);
                case "usb": return new CameraUsb(DirectShow.Abrir(endereco));
                case "serial":
                    Match serial = PortaSerial.Match(endereco);
                    if (!serial.Success) break;
                    return new CameraVisca(LinhaVisca.PeloCaboSerial(serial.Groups[1].Value.ToUpperInvariant(), Numero(serial.Groups[2]), EsperaVisca));
                case "rede":
                    if (!RedeCerta(endereco)) throw new CameraException(PedidoDeIp);
                    Match rede = Rede.Match(endereco);
                    return new CameraVisca(LinhaVisca.PelaRede(rede.Groups[1].Value, Numero(rede.Groups[2]), EsperaVisca));
            }
            throw new CameraException("Não entendi o endereço da câmera. Escolha de novo na lista.");
        }

        /// <summary>IP com quatro números e, se houver, uma porta que existe.</summary>
        public static bool RedeCerta(string endereco)
        {
            Match m = Rede.Match(endereco);
            return m.Success && IPAddress.TryParse(m.Groups[1].Value, out _) && Numero(m.Groups[2]) <= IPEndPoint.MaxPort;
        }

        private static int Numero(Group grupo) => grupo.Success ? int.Parse(grupo.Value) : 0;
    }
}
