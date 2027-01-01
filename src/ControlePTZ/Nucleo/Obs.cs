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

    /// <summary>O OBS está com o vídeo da câmera, e é dele que vem a captura de cada tecla. O programa só lê: nada na live muda.</summary>
    public interface IObs
    {
        void Ligar(string senha, int porta);
        void Desligar();
        /// <summary>Pede uma imagem do que esta câmera mostra. O nome volta junto com ela.</summary>
        void Fotografar(string fonte, string nome);
    }
}
