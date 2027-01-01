using System;
using System.Collections.Generic;

namespace ControlePTZ.Motor
{
    /// <summary>
    /// Câmera de mentira com motor e lente que levam tempo para andar.
    /// Serve para treinar a equipe sem a câmera ligada e para os testes. Faz só o que uma câmera USB (UVC) faz.
    /// </summary>
    public sealed class CameraSimulada : ICamera
    {
        private const double PanPorSegundo = 60, TiltPorSegundo = 45;
        private const double PanViagem = 90, TiltViagem = 70, ZoomViagem = 1.1;

        private sealed class Parte { public double Onde, Velocidade; public double? Destino; }

        private readonly Func<long> _relogio;
        private readonly Parte _pan = new Parte(), _tilt = new Parte(), _zoom = new Parte { Onde = 100 }, _foco = new Parte { Onde = 50 };
        private readonly Dictionary<Ajuste, int> _ajustes = new Dictionary<Ajuste, int>();
        private readonly Dictionary<int, Posicao> _memoria = new Dictionary<int, Posicao>();
        private long _ultimo;
        private bool _focoAutomatico = true;

        public CameraSimulada(Func<long> relogio)
        {
            _relogio = relogio;
            _ultimo = relogio();
        }

        public string Nome => "Câmera de treino";

        public Recursos Recursos { get; } = new Recursos
        {
            VelocidadePan = 24,
            VelocidadeTilt = 20,
            VelocidadeZoom = 7,
            Pan = new Faixa(-170, 170, 1, 0),
            Tilt = new Faixa(-30, 90, 1, 0),
            Zoom = new Faixa(100, 2000, 1, 100),
            Foco = new Faixa(0, 100, 1, 50),
            Brilho = new Faixa(0, 14, 1, 7),
            Contraluz = new Faixa(0, 1, 1, 0),
            Contraste = new Faixa(0, 14, 1, 7),
            Saturacao = new Faixa(0, 14, 1, 7),
            FocoAutomatico = true
        };

        public void Girar(Eixo eixo, int velocidade)
        {
            Avancar();
            Parte parte = De(eixo);
            parte.Destino = null;
            parte.Velocidade = eixo == Eixo.Pan ? velocidade / 24.0 * PanPorSegundo
                : eixo == Eixo.Tilt ? velocidade / 20.0 * TiltPorSegundo
                : velocidade / 7.0 * ZoomViagem;
        }

        public void Apontar(Eixo eixo, int valor)
        {
            Avancar();
            De(eixo).Velocidade = 0;
            De(eixo).Destino = Recursos.FaixaDe(eixo).Ajustar(valor);
            if (eixo == Eixo.Foco) _focoAutomatico = false;
        }

        public int? Ler(Eixo eixo)
        {
            Avancar();
            return (int)Math.Round(De(eixo).Onde);
        }

        public bool OutroGiro() => false;
        public string Giro { get => ""; set { } }
        public void FocoAutomatico(bool ligado) => _focoAutomatico = ligado;
        public bool? LerFocoAutomatico() => _focoAutomatico;
        public bool OutroZoom() => false;
        public string GiroDoZoom { get => ""; set { } }
        public void Ajustar(Ajuste ajuste, int valor) => _ajustes[ajuste] = Recursos.FaixaDe(ajuste).Ajustar(valor);
        public int? LerAjuste(Ajuste ajuste) => _ajustes.TryGetValue(ajuste, out int v) ? v : Recursos.FaixaDe(ajuste).Padrao;
        public void Funcao(Funcao funcao, bool ligar) { if (funcao == Motor.Funcao.Recalibrar) Centro(); }

        public void Memoria(bool gravar, int numero)
        {
            if (gravar) _memoria[numero] = new Posicao { Pan = Ler(Eixo.Pan), Tilt = Ler(Eixo.Tilt), Zoom = Ler(Eixo.Zoom) };
            else if (_memoria.TryGetValue(numero, out Posicao p))
            {
                Apontar(Eixo.Pan, p.Pan.Value);
                Apontar(Eixo.Tilt, p.Tilt.Value);
                Apontar(Eixo.Zoom, p.Zoom.Value);
            }
        }

        public void Centro()
        {
            Apontar(Eixo.Pan, 0);
            Apontar(Eixo.Tilt, 0);
        }

        public void PararLente() => Girar(Eixo.Zoom, 0);
        public void InsistirParada() { Girar(Eixo.Pan, 0); Girar(Eixo.Tilt, 0); }
        public bool Viva() => true;
        public string Detalhes() => "Câmera simulada: nenhum aparelho de verdade respondeu.\n";
        public void Dispose() { }

        private Parte De(Eixo eixo) => eixo == Eixo.Pan ? _pan : eixo == Eixo.Tilt ? _tilt : eixo == Eixo.Zoom ? _zoom : _foco;

        private void Avancar()
        {
            long agora = _relogio();
            double segundos = (agora - _ultimo) / 1000.0;
            _ultimo = agora;
            if (segundos <= 0) return;
            AndarReto(_pan, Recursos.Pan, PanViagem, segundos);
            AndarReto(_tilt, Recursos.Tilt, TiltViagem, segundos);
            AndarReto(_foco, Recursos.Foco, 80, segundos);

            // A lente anda em proporção: de 1x a 2x leva o mesmo tempo que de 5x a 10x.
            var zoom = new Parte { Onde = Math.Log(_zoom.Onde), Velocidade = _zoom.Velocidade, Destino = _zoom.Destino == null ? (double?)null : Math.Log(_zoom.Destino.Value) };
            Mexer(zoom, Math.Log(100), Math.Log(2000), ZoomViagem, segundos);
            _zoom.Onde = Math.Exp(zoom.Onde);
        }

        private static void AndarReto(Parte parte, Faixa faixa, double viagem, double segundos) =>
            Mexer(parte, faixa.Min, faixa.Max, viagem, segundos);

        private static void Mexer(Parte parte, double min, double max, double viagem, double segundos)
        {
            if (parte.Destino != null)
            {
                double falta = parte.Destino.Value - parte.Onde, passo = viagem * segundos;
                parte.Onde = Math.Abs(falta) <= passo ? parte.Destino.Value : parte.Onde + Math.Sign(falta) * passo;
            }
            else parte.Onde += parte.Velocidade * segundos;
            parte.Onde = Math.Max(min, Math.Min(max, parte.Onde));
        }
    }
}
