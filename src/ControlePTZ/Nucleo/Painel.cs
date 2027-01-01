using ControlePTZ.Motor;

namespace ControlePTZ.Nucleo
{
    /// <summary>Um toque na tela. Nomes curtos porque viajam muitas vezes por segundo.</summary>
    public sealed class AcaoPainel
    {
        /// <summary>O que fazer.</summary>
        public string A { get; set; }
        /// <summary>Tecla da tela e se ela está apertada.</summary>
        public string K { get; set; }
        public bool D { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public string V { get; set; }
        public int N { get; set; }
    }

    public sealed class TeclaPainel
    {
        public string Nome { get; set; }
        /// <summary>livre: sem nome nem posição. vazia: tem nome e falta gravar. pronta: leva a câmera.</summary>
        public string Estado { get; set; }
        public bool Atual { get; set; }
        /// <summary>Cena do OBS que a tecla chama, e se ela deixou de existir lá.</summary>
        public string Cena { get; set; }
        public bool Sumiu { get; set; }
        /// <summary>A live mostra esta tecla agora: a cena dela está no ar e, se ela leva a câmera, a câmera está lá.</summary>
        public bool NoAr { get; set; }
        /// <summary>Nome e versão da foto do que a tecla enquadra, para a tela pedir. Nulo: ainda não há.</summary>
        public string Foto { get; set; }
    }

    public sealed class TestePainel
    {
        public bool Rodando { get; set; }
        public double Progresso { get; set; }
        public string Etapa { get; set; }
        public string Relatorio { get; set; }
    }

    public sealed class ObsPainel
    {
        /// <summary>A pessoa já ligou o programa ao OBS uma vez.</summary>
        public bool Configurado { get; set; }
        public bool Ligado { get; set; }
        /// <summary>"senha" não confere, "fechado" não respondeu. Nulo: nada de errado.</summary>
        public string Problema { get; set; }
        /// <summary>As câmeras que existem no OBS e as que este programa controla.</summary>
        public string[] Fontes { get; set; }
        public string[] Usadas { get; set; }
        /// <summary>O que a live mostra enquanto a câmera gira: "parada", "cena" ou "giro".</summary>
        public string Giro { get; set; }
        public string Cobertura { get; set; }
        /// <summary>As cenas do OBS, e as que podem cobrir o giro por não mostrarem esta câmera.</summary>
        public string[] Cenas { get; set; }
        public string[] Cobrem { get; set; }
        /// <summary>O programa abre o OBS quando é aberto.</summary>
        public bool Junto { get; set; }
        public int Folga { get; set; }
        public bool Parada { get; set; }
    }

    /// <summary>Tudo o que a tela precisa para se desenhar. Ela não guarda nada por conta própria.</summary>
    public sealed class EstadoPainel
    {
        public bool Modo { get; set; }
        public bool Editando { get; set; }
        public int? Selecionada { get; set; }
        /// <summary>O Gravar está aceso, esperando o número da cena.</summary>
        public bool Gravando { get; set; }
        public int Velocidade { get; set; }
        public string Mensagem { get; set; }
        /// <summary>A última gravação ainda pode ser desfeita: o número da tecla.</summary>
        public int? Desfazer { get; set; }
        /// <summary>Tecla segurada para confirmar. A tela mostra ela enchendo.</summary>
        public string Enchendo { get; set; }
        /// <summary>Tecla do lugar para onde a câmera está indo.</summary>
        public string Destino { get; set; }
        /// <summary>Janela pequena, só com as cenas.</summary>
        public bool Compacto { get; set; }
        public bool Fixa { get; set; }
        /// <summary>Número da versão mais nova do programa, se saiu uma e a pessoa não dispensou o aviso.</summary>
        public string VersaoNova { get; set; }
        /// <summary>Problema que continua na tela até ser resolvido.</summary>
        public string Aviso { get; set; }
        public string[] Apertadas { get; set; }
        public TeclaPainel[] Teclas { get; set; }
        public EstadoCamera Camera { get; set; }
        public TestePainel Teste { get; set; }
        public CameraDisponivel[] Cameras { get; set; }
        public string Escolhida { get; set; }
        public ObsPainel Obs { get; set; }
        /// <summary>Lados trocados nesta câmera: "x" para esquerda e direita, "y" para cima e baixo.</summary>
        public string Trocados { get; set; }
    }
}
