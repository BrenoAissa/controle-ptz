using ControlePTZ.Motor.Usb;

namespace ControlePTZ.Nucleo
{
    /// <summary>Uma câmera dentro do OBS: o nome que a equipe deu a ela lá e o aparelho do Windows que ela mostra.</summary>
    public sealed class FonteObs
    {
        public string Nome { get; set; }
        public DispositivoVideo Aparelho { get; set; }
    }

    public sealed class EstadoObs
    {
        public bool Ligado { get; set; }
        /// <summary>"senha" não confere, "fechado" não respondeu. Nulo: nada de errado.</summary>
        public string Problema { get; set; }
        public FonteObs[] Fontes { get; set; } = new FonteObs[0];
    }

    /// <summary>O que o painel pede ao OBS. Nenhuma ordem espera: a resposta chega depois.</summary>
    public interface IObs
    {
        void Ligar(string senha, int porta);
        void Desligar();
        /// <summary>Para a imagem destas câmeras no último quadro.</summary>
        void Segurar(string[] fontes);
        /// <summary>Volta ao vivo.</summary>
        void Soltar();
    }
}
