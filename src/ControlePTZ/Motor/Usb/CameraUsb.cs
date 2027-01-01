using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ControlePTZ.Motor.Usb
{
    /// <summary>O que o driver de vídeo do Windows oferece. Os métodos devolvem o HRESULT.</summary>
    public interface IControlesUsb : IDisposable
    {
        string Nome { get; }
        bool Presente { get; }
        int Faixa(bool imagem, int id, out int min, out int max, out int passo, out int padrao, out int capacidades);
        int Ler(bool imagem, int id, out int valor, out int bandeiras);
        int Definir(bool imagem, int id, int valor, int bandeiras);
        /// <summary>Caminho alternativo para o comando de velocidade (IKsPropertySet). O segundo valor é o tilt, nos pedidos que levam os dois eixos.</summary>
        int DefinirDireto(int id, int valor, int bandeiras, int segundo = 0);
    }

    public sealed class DispositivoVideo
    {
        private static readonly Regex Modelo = new Regex(@"^\\\\\?\\usb#vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase);

        public string Nome { get; set; }
        public string Caminho { get; set; }

        /// <summary>Identifica o modelo sem depender da porta USB em que a câmera foi ligada.</summary>
        public string Chave
        {
            get
            {
                Match m = Modelo.Match(Caminho ?? "");
                return m.Success ? $"usb-{m.Groups[1].Value}-{m.Groups[2].Value}".ToLowerInvariant() : "";
            }
        }

        public bool Fisica => Chave != "";
    }

    /// <summary>
    /// Câmera USB no padrão UVC. Usa só os controles do driver do Windows e nunca abre o vídeo,
    /// por isso pode funcionar enquanto o OBS transmite.
    /// </summary>
    public sealed class CameraUsb : ICamera
    {
        private const int Automatico = 0x1, Manual = 0x2, Relativo = 0x10;
        private const int Foco = 6, PanRelativo = 10, TiltRelativo = 11, ZoomRelativo = 13, PanTiltRelativo = 17;

        private struct Modo
        {
            public readonly bool Direto, Junto;
            public readonly int Bandeiras;
            public Modo(bool direto, int bandeiras, bool junto = false) { Direto = direto; Bandeiras = bandeiras; Junto = junto; }
            public override string ToString() => (Junto ? "PanTilt junto" : Direto ? "IKsPropertySet" : "IAMCameraControl") + $" 0x{Bandeiras:X}";
        }

        /// <summary>
        /// Cada driver aceita uma combinação. "Manual" sozinho fica por último de propósito:
        /// numa Logitech PTZ Pro 2 ele faz a câmera andar e ignorar a parada.
        /// </summary>
        private static readonly Modo[] Modos =
        {
            new Modo(false, Relativo | Manual), new Modo(false, Relativo), new Modo(false, 0),
            new Modo(true, Relativo), new Modo(true, Relativo | Manual), new Modo(true, 0),
            new Modo(false, Manual)
        };

        /// <summary>
        /// Para a câmera que aceita a ordem e fica parada. Desde o Windows 11 24H2 há as que ignoram um eixo sozinho,
        /// então o pedido com os dois eixos vem antes.
        /// </summary>
        private static readonly Modo[] Outros =
        {
            new Modo(true, Relativo | Manual, junto: true), new Modo(true, Relativo, junto: true),
            new Modo(false, Relativo), new Modo(false, 0), new Modo(false, Manual)
        };

        /// <summary>A lente tem controle próprio. Aqui entram todos, porque o programa começa indo por posição.</summary>
        private static readonly Modo[] DaLente =
        {
            new Modo(false, Relativo | Manual), new Modo(false, Relativo), new Modo(true, Relativo), new Modo(false, 0), new Modo(false, Manual)
        };

        private readonly IControlesUsb _driver;
        private readonly Faixa _velPan, _velTilt, _velZoom;
        /// <summary>O que esta câmera respondia ao conectar. Só a falta disso conta como sumiço.</summary>
        private readonly Func<bool>[] _pulsos;
        private Modo? _modo;
        /// <summary>Qual dos <see cref="Outros"/> está em uso, ou -1.</summary>
        private int _outro = -1, _lente = -1;
        private int _pan, _tilt;
        private bool _paradaReforcada;
        private int _falhasSeguidas;
        private readonly Stopwatch _relogio = new Stopwatch();
        private double _tempoDasOrdens, _ordemMaisLonga;
        private int _ordens;

        public CameraUsb(IControlesUsb driver)
        {
            _driver = driver;
            _velPan = LerVelocidades(PanRelativo);
            _velTilt = LerVelocidades(TiltRelativo);
            _velZoom = LerVelocidades(ZoomRelativo);
            Recursos = new Recursos
            {
                VelocidadePan = Niveis(_velPan),
                VelocidadeTilt = Niveis(_velTilt),
                VelocidadeZoom = Niveis(_velZoom),
                Pan = LerFaixa(false, 0),
                Tilt = LerFaixa(false, 1),
                Zoom = LerFaixa(false, 3),
                Foco = LerFaixa(false, Foco),
                FocoAutomatico = _driver.Faixa(false, Foco, out _, out _, out _, out _, out int capacidades) >= 0 && (capacidades & Automatico) != 0,
                Brilho = LerFaixa(true, IdDe(Ajuste.Brilho)),
                Contraluz = LerFaixa(true, IdDe(Ajuste.Contraluz)),
                Contraste = LerFaixa(true, IdDe(Ajuste.Contraste)),
                Saturacao = LerFaixa(true, IdDe(Ajuste.Saturacao))
            };
            _pulsos = new[] { (false, 3), (false, 0), (false, 1), (false, Foco), (true, 0), (true, 8), (true, 1), (true, 3) }
                .Select(p => (Func<bool>)(() => Ler(p.Item1, p.Item2) != null)).Where(responde => responde()).ToArray();
            if (_pulsos.Length > 0) return;
            // Câmera que não informa valor nenhum: a faixa de velocidade ainda mostra se esta conexão serve.
            _pulsos = new[] { PanRelativo, TiltRelativo, ZoomRelativo }
                .Select(id => (Func<bool>)(() => _driver.Faixa(false, id, out _, out _, out _, out _, out _) >= 0)).Where(responde => responde()).ToArray();
        }

        public string Nome => _driver.Nome;
        public Recursos Recursos { get; }

        /// <summary>Como o comando de velocidade está sendo mandado, para o relatório de teste.</summary>
        public string ModoDeVelocidade => _modo == null ? "ainda não usado"
            : _modo.Value + (_paradaReforcada ? ", parada reforçada" : "");

        public void Girar(Eixo eixo, int velocidade)
        {
            int id = eixo == Eixo.Pan ? PanRelativo : eixo == Eixo.Tilt ? TiltRelativo : ZoomRelativo;
            Faixa faixa = eixo == Eixo.Pan ? _velPan : eixo == Eixo.Tilt ? _velTilt : _velZoom;
            int valor = velocidade == 0 || faixa == null ? 0
                : Math.Sign(velocidade) * faixa.Ajustar(faixa.Min + Math.Abs(velocidade) - 1);
            if (id == PanRelativo) _pan = valor;
            if (id == TiltRelativo) _tilt = valor;
            if (id == ZoomRelativo && _lente >= 0) { Exigir(Mandar(DaLente[_lente], id, valor), "dar zoom"); return; }
            if (velocidade == 0 && _paradaReforcada) { PararDeTodosOsJeitos(id); return; }

            int primeiroErro = 0;
            if (_modo != null)
            {
                int resultado = Mandar(_modo.Value, id, valor);
                if (resultado >= 0) return;
                if (_outro >= 0 && id != ZoomRelativo) Exigir(resultado, "mover");
            }
            foreach (Modo modo in Modos)
            {
                int resultado = Mandar(modo, id, valor);
                if (resultado >= 0) { if (_outro < 0) _modo = modo; return; }
                if (primeiroErro == 0) primeiroErro = resultado;
            }
            Exigir(primeiroErro, "mover");
        }

        public void PararLente() { foreach (Modo modo in DaLente) Mandar(modo, ZoomRelativo, 0); }

        public void InsistirParada()
        {
            _paradaReforcada = true;
            _pan = _tilt = 0;
            if (_velPan != null) PararDeTodosOsJeitos(PanRelativo);
            if (_velTilt != null) PararDeTodosOsJeitos(TiltRelativo);
        }

        public bool OutroGiro()
        {
            _pan = _tilt = 0;
            _paradaReforcada = false; // cada comando é julgado pela própria parada
            while (++_outro < Outros.Length)
            {
                if (Outros[_outro].Equals(_modo) || Mandar(Outros[_outro], _velPan != null ? PanRelativo : TiltRelativo, 0) < 0) continue;
                _modo = Outros[_outro];
                return true;
            }
            Giro = "";
            return false;
        }

        public string Giro
        {
            get => _outro < 0 ? "" : Outros[_outro].ToString();
            set
            {
                _outro = Array.FindIndex(Outros, m => m.ToString() == value);
                _modo = _outro < 0 ? (Modo?)null : Outros[_outro];
            }
        }

        /// <summary>O tempo de cada ordem vai para o relatório: há câmera que só responde quando termina de andar.</summary>
        public void Apontar(Eixo eixo, int valor)
        {
            _relogio.Restart();
            int resultado = _driver.Definir(false, IdDe(eixo), valor, Manual);
            double demorou = _relogio.Elapsed.TotalMilliseconds;
            _ordens++;
            _tempoDasOrdens += demorou;
            _ordemMaisLonga = Math.Max(_ordemMaisLonga, demorou);
            Exigir(resultado, "posicionar");
        }

        public int? Ler(Eixo eixo) => Recursos.FaixaDe(eixo) == null ? null : Ler(false, IdDe(eixo));

        public void FocoAutomatico(bool ligado)
        {
            int distancia = Ler(false, Foco) ?? Recursos.Foco?.Padrao ?? 0;
            Exigir(_driver.Definir(false, Foco, distancia, ligado ? Automatico : Manual), "ajustar o foco");
        }

        public bool? LerFocoAutomatico() =>
            Recursos.FocoAutomatico && _driver.Ler(false, Foco, out _, out int bandeiras) >= 0 ? (bandeiras & Automatico) != 0 : (bool?)null;

        public bool OutroZoom()
        {
            while (++_lente < DaLente.Length)
                if (Mandar(DaLente[_lente], ZoomRelativo, 0) >= 0) return true;
            _lente = -1;
            return false;
        }

        public string GiroDoZoom
        {
            get => _lente < 0 ? "" : DaLente[_lente].ToString();
            set => _lente = Array.FindIndex(DaLente, m => m.ToString() == value);
        }

        public void Ajustar(Ajuste ajuste, int valor) => Exigir(_driver.Definir(true, IdDe(ajuste), valor, Manual), "ajustar a imagem");
        public int? LerAjuste(Ajuste ajuste) => Recursos.FaixaDe(ajuste) == null ? null : Ler(true, IdDe(ajuste));

        // O padrão UVC não tem comando para estas funções. O painel só as acende por VISCA.
        public void Funcao(Funcao funcao, bool ligar) => throw new CameraException("O USB não leva este comando.");
        public void Memoria(bool gravar, int numero) => throw new CameraException("A câmera não guarda presets pelo USB.");
        public void Centro() => throw new CameraException("Pelo USB, o centro é uma posição como as outras.");

        public bool Viva()
        {
            if (_pulsos.Any(responde => responde())) { _falhasSeguidas = 0; return true; }
            return _driver.Presente && (_pulsos.Length == 0 || ++_falhasSeguidas < 3);
        }

        public string Detalhes()
        {
            var texto = new StringBuilder();
            texto.Append("Velocidade: ").Append(ModoDeVelocidade).Append('\n');
            if (_lente >= 0) texto.Append("Velocidade do zoom: ").Append(GiroDoZoom).Append('\n');
            if (_ordens > 0) texto.Append($"Ordens de posição: {_ordens}, em média {_tempoDasOrdens / _ordens:0} ms cada, a mais longa {_ordemMaisLonga:0} ms\n");
            foreach (bool imagem in new[] { false, true })
                foreach (KeyValuePair<int, string> c in imagem ? NomesImagem : NomesCamera)
                {
                    int resultado = _driver.Faixa(imagem, c.Key, out int min, out int max, out int passo, out int padrao, out int capacidades);
                    if (resultado < 0) { texto.Append($"{c.Value}: não tem (0x{resultado:X8})\n"); continue; }
                    int leitura = _driver.Ler(imagem, c.Key, out int valor, out int bandeiras);
                    texto.Append($"{c.Value}: {min} a {max}, passo {passo}, padrão {padrao}, capacidades 0x{capacidades:X}, agora ")
                        .Append(leitura < 0 ? $"sem leitura (0x{leitura:X8})" : $"{valor} (0x{bandeiras:X})").Append('\n');
                }
            return texto.ToString();
        }

        private static readonly Dictionary<int, string> NomesCamera = new Dictionary<int, string>
        {
            [0] = "Pan", [1] = "Tilt", [2] = "Roll", [3] = "Zoom", [4] = "Exposição", [5] = "Íris", [6] = "Foco", [9] = "PanTilt junto",
            [10] = "Pan velocidade", [11] = "Tilt velocidade", [13] = "Zoom velocidade", [16] = "Foco velocidade", [17] = "PanTilt velocidade"
        };

        private static readonly Dictionary<int, string> NomesImagem = new Dictionary<int, string>
        {
            [0] = "Brilho", [1] = "Contraste", [2] = "Matiz", [3] = "Saturação", [4] = "Nitidez", [5] = "Gama", [7] = "Branco", [8] = "Contraluz", [9] = "Ganho"
        };

        public void Dispose() => _driver.Dispose();

        private int Mandar(Modo modo, int id, int valor) =>
            modo.Junto && id != ZoomRelativo ? _driver.DefinirDireto(PanTiltRelativo, _pan, modo.Bandeiras, _tilt)
            : modo.Direto && !modo.Junto ? _driver.DefinirDireto(id, valor, modo.Bandeiras)
            : _driver.Definir(false, id, valor, modo.Bandeiras);

        private void PararDeTodosOsJeitos(int id)
        {
            int erro = -1;
            foreach (Modo modo in Modos.Concat(Outros.Where(m => m.Junto)))
            {
                int resultado = Mandar(modo, id, 0);
                if (resultado >= 0) erro = 0;
                else if (erro == -1) erro = resultado;
            }
            Exigir(erro, "parar");
        }

        private Faixa LerFaixa(bool imagem, int id) =>
            _driver.Faixa(imagem, id, out int min, out int max, out int passo, out int padrao, out _) >= 0 && max > min
                ? new Faixa(min, max, passo, padrao) : null;

        private Faixa LerVelocidades(int id)
        {
            if (_driver.Faixa(false, id, out int min, out int max, out int passo, out _, out _) >= 0)
            {
                // Alguns drivers informam a faixa com sinal; aqui interessa só a intensidade.
                int menor = Math.Max(1, min), maior = Math.Max(menor, max);
                return new Faixa(menor, maior, passo, menor);
            }
            foreach (Modo modo in Modos)
                if (Mandar(modo, id, 0) >= 0) return new Faixa(1, 1, 1, 1);
            return null;
        }

        private static int Niveis(Faixa velocidades) => velocidades == null ? 0 : velocidades.Max - velocidades.Min + 1;

        private int? Ler(bool imagem, int id) => _driver.Ler(imagem, id, out int valor, out _) >= 0 ? valor : (int?)null;

        private static int IdDe(Eixo eixo) => eixo == Eixo.Pan ? 0 : eixo == Eixo.Tilt ? 1 : eixo == Eixo.Zoom ? 3 : Foco;

        private static int IdDe(Ajuste ajuste) => ajuste == Ajuste.Brilho ? 0 : ajuste == Ajuste.Contraste ? 1 : ajuste == Ajuste.Saturacao ? 3 : 8;

        private static void Exigir(int resultado, string oQue)
        {
            if (resultado < 0) throw new CameraException($"A câmera não aceitou o comando para {oQue} (0x{resultado:X8}).");
        }
    }
}
