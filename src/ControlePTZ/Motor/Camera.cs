using System;

namespace ControlePTZ.Motor
{
    public enum Eixo { Pan, Tilt, Zoom, Foco }
    public enum Ajuste { Brilho, Contraluz, Contraste, Saturacao }
    public enum Funcao { Seguir, Menu, Dormir, Recalibrar }

    /// <summary>Limites que a câmera informa para um controle.</summary>
    public sealed class Faixa
    {
        public Faixa(int min, int max, int passo, int padrao) { Min = min; Max = max; Passo = passo; Padrao = padrao; }
        public int Min { get; }
        public int Max { get; }
        public int Passo { get; }
        public int Padrao { get; }

        /// <summary>Valor aceito mais próximo. Os passos contam a partir do mínimo.</summary>
        public int Ajustar(double valor)
        {
            int passo = Math.Max(1, Passo);
            double limitado = Math.Max(Min, Math.Min(Max, valor));
            int ajustado = Min + (int)Math.Round((limitado - Min) / passo, MidpointRounding.AwayFromZero) * passo;
            return ajustado > Max ? ajustado - passo : ajustado;
        }
    }

    /// <summary>O que esta câmera aceita. Velocidade zero ou faixa nula querem dizer "não tem".</summary>
    public sealed class Recursos
    {
        public int VelocidadePan, VelocidadeTilt, VelocidadeZoom, VelocidadeFoco;
        public Faixa Pan, Tilt, Zoom, Foco, Brilho, Contraluz, Contraste, Saturacao;
        public bool FocoAutomatico, PresetsNaCamera, Seguir, Menu, Dormir, Recalibrar;
        public Recursos Copia() => (Recursos)MemberwiseClone();

        public Faixa FaixaDe(Eixo eixo) => eixo == Eixo.Pan ? Pan : eixo == Eixo.Tilt ? Tilt : eixo == Eixo.Zoom ? Zoom : Foco;

        public Faixa FaixaDe(Ajuste ajuste) => ajuste == Ajuste.Brilho ? Brilho : ajuste == Ajuste.Contraluz ? Contraluz
            : ajuste == Ajuste.Contraste ? Contraste : Saturacao;
    }

    /// <summary>Um enquadramento. Campo vazio: a câmera não informa aquele valor.</summary>
    public sealed class Posicao
    {
        public int? Pan, Tilt, Zoom, Foco;
        public bool? FocoAutomatico;
    }

    public sealed class CameraException : Exception
    {
        public CameraException(string mensagem) : base(mensagem) { }
    }

    public interface ICamera : IDisposable
    {
        string Nome { get; }
        Recursos Recursos { get; }
        /// <summary>Movimento contínuo. Zero para. Positivo: direita, cima, aproximar.</summary>
        void Girar(Eixo eixo, int velocidade);
        /// <summary>Vai para um valor dentro da faixa do eixo. No foco, desliga o automático.</summary>
        void Apontar(Eixo eixo, int valor);
        int? Ler(Eixo eixo);
        /// <summary>
        /// Chamado quando a câmera aceita a ordem de girar e não sai do lugar: passa a usar outro comando para a mesma coisa.
        /// Falso quando não há mais nenhum; aí volta ao primeiro.
        /// </summary>
        bool OutroGiro();
        /// <summary>O comando de girar escolhido por <see cref="OutroGiro"/>, para voltar a ele em outro dia. Vazio é o primeiro.</summary>
        string Giro { get; set; }
        /// <summary>O mesmo para a lente, quando o zoom com a tecla segurada pode andar sem parar.</summary>
        bool OutroZoom();
        string GiroDoZoom { get; set; }
        void FocoAutomatico(bool ligado);
        bool? LerFocoAutomatico();
        void Ajustar(Ajuste ajuste, int valor);
        int? LerAjuste(Ajuste ajuste);
        void Funcao(Funcao funcao, bool ligar);
        /// <summary>Presets guardados dentro da própria câmera.</summary>
        void Memoria(bool gravar, int numero);
        void Centro();
        /// <summary>Chamado quando a posição continua mudando depois da parada.</summary>
        void InsistirParada();
        /// <summary>O mesmo para a lente.</summary>
        void PararLente();
        /// <summary>Falso quando a câmera foi desconectada.</summary>
        bool Viva();
        /// <summary>Tudo o que ela informou sobre si, para o relatório de teste.</summary>
        string Detalhes();
    }
}
