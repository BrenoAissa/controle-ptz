using System;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// Com uma câmera só, trocar de cena mostraria a câmera girando. Aqui a partida espera a imagem parar no OBS, e ela volta ao vivo
    /// quando a câmera chega. Na dúvida a imagem volta: uma live parada é pior do que uma live que mostra o giro.
    /// </summary>
    internal sealed class ImagemParada
    {
        /// <summary>O OBS responde em poucos milésimos. Se ele demorar mais do que isto, a câmera vai sem ele.</summary>
        private const int EsperaDoObs = 400;
        /// <summary>A transição dele já começou: aí vale esperar acabar.</summary>
        private const int EsperaDaTransicao = 5000;
        /// <summary>A ordem foi dada e a câmera nem saiu do lugar: não há o que esconder.</summary>
        private const int SemPartida = 1200;
        /// <summary>O máximo com a imagem parada, somando as trocas de ideia no caminho.</summary>
        public const int LimiteParada = 6000;

        private readonly Action _segurar, _soltar;
        private readonly Action<string> _voltou;
        private Action<bool> _partida;
        private string _destino;
        private bool _presa, _viajou;
        private long _respostaAte, _partiuEm, _limiteEm;
        private long? _soltarEm;

        /// <param name="voltou">Chamado com o destino quando a imagem volta ao vivo.</param>
        public ImagemParada(Action segurar, Action soltar, Action<string> voltou)
        {
            _segurar = segurar;
            _soltar = soltar;
            _voltou = voltou;
        }

        public bool Ativa => _presa || _partida != null;
        /// <summary>O máximo escondendo a câmera. Com outra cena no ar, dá para esperar mais do que com a imagem parada.</summary>
        public int Limite { get; set; } = LimiteParada;

        /// <param name="partida">Move a câmera. Recebe se a imagem está mesmo parada.</param>
        public void Partir(string destino, Action<bool> partida, long agora)
        {
            bool esperando = _partida != null;
            _destino = destino;
            _soltarEm = null;
            _partida = partida;
            if (_presa) { Comecar(true, agora); return; }
            if (esperando) return;
            _respostaAte = agora + EsperaDoObs;
            _segurar();
        }

        public void Segurou(RespostaObs resposta, long agora)
        {
            if (_partida == null) return;
            if (resposta == RespostaObs.Esperando) { _respostaAte = agora + EsperaDaTransicao; return; }
            bool certo = resposta == RespostaObs.Sim;
            if (certo) _limiteEm = agora + Limite;
            Comecar(certo, agora);
        }

        private void Comecar(bool presa, long agora)
        {
            Action<bool> partida = _partida;
            _partida = null;
            _presa = presa;
            _viajou = false;
            _partiuEm = agora;
            partida(presa);
        }

        /// <param name="espera">Quanto ainda segurar: o que falta do caminho e a folga para a imagem chegar ao OBS.</param>
        public void Chegou(string destino, int espera, long agora)
        {
            if (_presa && destino == _destino) _soltarEm = agora + espera;
        }

        public void Viajando(bool sim, int folga, long agora)
        {
            if (!_presa) return;
            if (!sim && _viajou && _soltarEm == null) _soltarEm = agora + folga; // parou no caminho, sem dizer que chegou
            _viajou = sim;
        }

        /// <summary>Alguém pegou a câmera na mão, ela caiu ou o programa vai fechar: a imagem volta já, e a partida que esperava não acontece.</summary>
        public void Largar()
        {
            if (!Ativa) return;
            _partida = null;
            _presa = false;
            _soltar();
            _voltou(_destino);
        }

        public void Tick(long agora)
        {
            if (_partida != null && agora >= _respostaAte)
            {
                _soltar(); // se ele acordar tarde, não fica preso
                Comecar(false, agora);
            }
            if (!_presa) return;
            if (agora >= _limiteEm || agora >= _soltarEm || (_soltarEm == null && !_viajou && agora - _partiuEm > SemPartida)) Largar();
        }
    }
}
