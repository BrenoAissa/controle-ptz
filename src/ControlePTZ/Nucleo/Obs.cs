using ControlePTZ.Motor.Usb;

namespace ControlePTZ.Nucleo
{
    /// <summary>Uma câmera dentro do OBS: o nome que a equipe deu a ela lá e o aparelho do Windows que ela mostra.</summary>
    public sealed class FonteObs
    {
        public string Nome { get; set; }
        public DispositivoVideo Aparelho { get; set; }
    }

    public sealed class CenaObs
    {
        public string Nome { get; set; }
        /// <summary>Tudo o que aparece nela, também dentro de grupos e de outras cenas. O que está com o olho fechado não conta.</summary>
        public string[] Fontes { get; set; } = new string[0];
    }

    public sealed class EstadoObs
    {
        public bool Ligado { get; set; }
        /// <summary>"senha" não confere, "fechado" não respondeu. Nulo: nada de errado.</summary>
        public string Problema { get; set; }
        public FonteObs[] Fontes { get; set; } = new FonteObs[0];
        /// <summary>Na ordem da tela do OBS.</summary>
        public CenaObs[] Cenas { get; set; } = new CenaObs[0];
        /// <summary>A cena que está na live.</summary>
        public string NoAr { get; set; }
    }

    /// <summary>O que fazer no OBS enquanto a câmera gira.</summary>
    public sealed class Troca
    {
        /// <summary>A câmera deste programa dentro do OBS.</summary>
        public string[] Fontes { get; set; }
        /// <summary>Cena que fica no ar enquanto ela gira. Nula: a imagem dela para no último quadro.</summary>
        public string Cobertura { get; set; }
        /// <summary>Cena do OBS que a tecla pede. Nula: o OBS continua na mesma.</summary>
        public string Alvo { get; set; }
    }

    public enum RespostaObs
    {
        Nao,
        /// <summary>Ninguém vê a câmera agora: ela pode girar.</summary>
        Sim,
        /// <summary>A transição do OBS começou e falta acabar.</summary>
        Esperando
    }

    /// <summary>O que o painel pede ao OBS. Nenhuma ordem espera: a resposta chega depois.</summary>
    public interface IObs
    {
        /// <summary>Abre o programa OBS, se ele estiver fechado.</summary>
        /// <param name="pediram">A pessoa clicou, então ela precisa saber se não deu.</param>
        void Abrir(bool pediram);
        void Ligar(string senha, int porta);
        void Desligar();
        /// <summary>Tira a câmera da vista da live, parando a imagem dela ou pondo outra cena no ar.</summary>
        void Esconder(Troca troca);
        /// <summary>Volta ao vivo, na cena pedida ou na que estava no ar antes.</summary>
        void Revelar(string alvo);
        /// <summary>Troca a cena do OBS agora.</summary>
        void Mostrar(string cena);
        /// <summary>Pede uma foto do que a câmera mostra. O nome volta junto com ela.</summary>
        void Fotografar(string fonte, string nome);
    }
}
