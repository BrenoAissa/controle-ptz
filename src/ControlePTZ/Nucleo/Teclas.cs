using System;
using System.Collections.Generic;
using System.Linq;

namespace ControlePTZ.Nucleo
{
    public enum Tecla
    {
        Nenhuma, N0, N1, N2, N3, N4, N5, N6, N7, N8, N9,
        Mais, Menos, Vezes, Dividir, Enter, Virgula,
        Cima, Baixo, Esquerda, Direita, Shift, NumLock
    }

    public sealed class EventoTecla
    {
        public Tecla Tecla { get; set; }
        public bool Desceu { get; set; }
    }

    /// <summary>
    /// Reconhece a tecla pelo lugar físico, não pela letra: funciona com Num Lock ligado ou desligado
    /// e em qualquer idioma de teclado.
    /// </summary>
    public static class MapaTeclas
    {
        private static readonly Dictionary<int, Tecla> Comuns = new Dictionary<int, Tecla>
        {
            [0x52] = Tecla.N0, [0x4F] = Tecla.N1, [0x50] = Tecla.N2, [0x51] = Tecla.N3, [0x4B] = Tecla.N4,
            [0x4C] = Tecla.N5, [0x4D] = Tecla.N6, [0x47] = Tecla.N7, [0x48] = Tecla.N8, [0x49] = Tecla.N9,
            [0x4E] = Tecla.Mais, [0x4A] = Tecla.Menos, [0x37] = Tecla.Vezes, [0x53] = Tecla.Virgula,
            [0x2A] = Tecla.Shift, [0x36] = Tecla.Shift
        };

        private static readonly Dictionary<int, Tecla> Estendidas = new Dictionary<int, Tecla>
        {
            [0x35] = Tecla.Dividir, [0x1C] = Tecla.Enter,
            [0x48] = Tecla.Cima, [0x50] = Tecla.Baixo, [0x4B] = Tecla.Esquerda, [0x4D] = Tecla.Direita,
            [0x45] = Tecla.NumLock, [0x36] = Tecla.Shift
        };

        public static Tecla De(int codigoFisico, bool estendida) =>
            (estendida ? Estendidas : Comuns).TryGetValue(codigoFisico, out Tecla tecla) ? tecla : Tecla.Nenhuma;
    }

    /// <summary>
    /// Decide de quem é cada tecla. Quem recebeu a descida recebe também a subida, mesmo que o modo
    /// mude no meio: é isso que impede uma seta de ficar presa.
    /// </summary>
    public sealed class CapturaTeclas
    {
        private enum Dono { Ninguem, Camera, CameraJaSolta, Outro }

        /// <summary>A última tecla apertada se repete dezenas de vezes por segundo. Calada por 2 s, o dedo já saiu.</summary>
        private const int UltimaCalada = 2000;
        private const int QualquerCalada = 15000;

        private readonly object _trava = new object();
        private readonly Dictionary<int, Dono> _donos = new Dictionary<int, Dono>();
        private readonly HashSet<int> _observadas = new HashSet<int>();
        private readonly Dictionary<int, long> _sinais = new Dictionary<int, long>();
        private readonly Func<long> _relogio;
        private int _ultima;

        public CapturaTeclas(Func<long> relogio) => _relogio = relogio;

        public bool ModoCamera { get; set; }
        public bool Digitando { get; set; }

        public bool Ocupada { get { lock (_trava) return _donos.Count > 0; } }

        /// <returns>Verdadeiro quando a tecla não deve chegar aos outros programas.</returns>
        public bool Processar(int codigoFisico, bool estendida, bool desceu, bool comAtalho, out EventoTecla evento)
        {
            evento = null;
            Tecla tecla = MapaTeclas.De(codigoFisico, estendida);
            int chave = Chave(codigoFisico, estendida);
            lock (_trava)
            {
                if (desceu) { _ultima = chave; _sinais[chave] = _relogio(); }
                if (tecla == Tecla.Nenhuma) return false;
                if (tecla == Tecla.Shift || tecla == Tecla.NumLock)
                {
                    evento = Observar(tecla, chave, desceu);
                    return false;
                }
                _donos.TryGetValue(chave, out Dono dono);
                if (!desceu)
                {
                    _donos.Remove(chave);
                    if (dono == Dono.Camera) evento = new EventoTecla { Tecla = tecla };
                    return dono == Dono.Camera || dono == Dono.CameraJaSolta;
                }
                if (dono != Dono.Ninguem) return dono != Dono.Outro;
                bool nossa = ModoCamera && !Digitando && !comAtalho;
                _donos[chave] = nossa ? Dono.Camera : Dono.Outro;
                if (nossa) evento = new EventoTecla { Tecla = tecla, Desceu = true };
                return nossa;
            }
        }

        /// <summary>
        /// Solta as teclas cuja subida se perdeu, como quando o Windows mostra a tela de permissão no meio do movimento.
        /// </summary>
        public IList<EventoTecla> Vigiar()
        {
            var soltas = new List<EventoTecla>();
            lock (_trava)
            {
                long agora = _relogio();
                foreach (int chave in _donos.Where(d => d.Value == Dono.Camera).Select(d => d.Key).ToArray())
                {
                    long calada = agora - _sinais[chave];
                    if (calada < (chave == _ultima ? UltimaCalada : QualquerCalada)) continue;
                    _donos.Remove(chave);
                    soltas.Add(new EventoTecla { Tecla = MapaTeclas.De(chave & 0xFF, (chave & 0x100) != 0) });
                }
            }
            return soltas;
        }

        public IList<EventoTecla> SoltarTudo()
        {
            var soltas = new List<EventoTecla>();
            lock (_trava)
            {
                foreach (int chave in _donos.Where(d => d.Value == Dono.Camera).Select(d => d.Key).ToArray())
                {
                    _donos[chave] = Dono.CameraJaSolta;
                    soltas.Add(new EventoTecla { Tecla = MapaTeclas.De(chave & 0xFF, (chave & 0x100) != 0) });
                }
            }
            return soltas;
        }

        private EventoTecla Observar(Tecla tecla, int chave, bool desceu)
        {
            bool mudou = desceu ? _observadas.Add(chave) : _observadas.Remove(chave);
            bool outroIgual = _observadas.Any(c => c != chave && MapaTeclas.De(c & 0xFF, (c & 0x100) != 0) == tecla);
            return mudou && !outroIgual ? new EventoTecla { Tecla = tecla, Desceu = desceu } : null;
        }

        private static int Chave(int codigo, bool estendida) => codigo | (estendida ? 0x100 : 0);
    }
}
