using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ControlePTZ.Nucleo
{
    /// <summary>
    /// A captura do que cada tecla enquadra. Ela só muda quando a pessoa grava: uma sai na hora, porque a câmera pode ir embora em
    /// seguida, e outra quando a câmera assenta no ponto exato que ficou guardado.
    /// </summary>
    internal sealed class Capturas
    {
        private const int Assentar = 1200;
        /// <summary>Com a câmera já fora da cena, uma imagem que demorou mais do que isto pode ser de outro lugar.</summary>
        private const int Fresca = 300;

        private readonly Armazem _armazem;
        private readonly Action<string> _pedir;
        /// <summary>Tecla → versão da captura dela, para a tela perceber a troca.</summary>
        private readonly Dictionary<string, int> _versoes = new Dictionary<string, int>();
        /// <summary>Número do pedido → de qual tecla é e quando saiu.</summary>
        private readonly Dictionary<string, KeyValuePair<string, long>> _aCaminho = new Dictionary<string, KeyValuePair<string, long>>();
        private int _conta;
        private string _assentando;
        private long _assentaEm;

        /// <param name="pedir">Pede uma imagem da câmera. O número volta junto com ela, em <see cref="Chegou"/>.</param>
        public Capturas(Armazem armazem, Action<string> pedir)
        {
            _armazem = armazem;
            _pedir = pedir;
        }

        public void Comecar() { foreach (string tecla in _armazem.Fotos()) _versoes[tecla] = 0; }

        /// <returns>Nome e versão da captura, ou nulo se a tecla não tem.</returns>
        public string De(string tecla) => _versoes.TryGetValue(tecla, out int versao) ? tecla + "?" + versao : null;

        /// <summary>A tecla deixou de valer para o lugar que a captura dela mostra.</summary>
        /// <returns>O que devolve a captura de antes, para quem desfizer.</returns>
        public Action Esquecer(string tecla)
        {
            byte[] antes = _armazem.LerFoto(tecla);
            Trocar(tecla, null);
            return () => Trocar(tecla, antes);
        }

        public void Tirar(string tecla, long agora)
        {
            Pedir(tecla, agora);
            _assentando = tecla;
            _assentaEm = agora + Assentar;
        }

        /// <param name="onde">A tecla da cena em que a câmera está parada. Nula se ela saiu de lá.</param>
        public void Tick(string onde, long agora)
        {
            if (_assentando == null || agora < _assentaEm) return;
            if (_assentando == onde) Pedir(onde, agora);
            _assentando = null;
        }

        public void Chegou(string pedido, byte[] jpg, string onde, long agora)
        {
            if (!_aCaminho.TryGetValue(pedido, out KeyValuePair<string, long> p)) return; // já gravaram outra, desfizeram ou liberaram a tecla
            _aCaminho.Remove(pedido);
            if (p.Key == onde || agora - p.Value <= Fresca) Guardar(p.Key, jpg);
        }

        private void Pedir(string tecla, long agora)
        {
            string pedido = (++_conta).ToString();
            _aCaminho[pedido] = new KeyValuePair<string, long>(tecla, agora);
            _pedir(pedido);
        }

        /// <summary>Troca sem esperar o OBS. O que ainda estiver a caminho para esta tecla não vale mais.</summary>
        private void Trocar(string tecla, byte[] jpg)
        {
            foreach (string pedido in _aCaminho.Where(p => p.Value.Key == tecla).Select(p => p.Key).ToArray()) _aCaminho.Remove(pedido);
            if (_assentando == tecla) _assentando = null;
            Guardar(tecla, jpg);
        }

        private void Guardar(string tecla, byte[] jpg)
        {
            _versoes.Remove(tecla);
            try
            {
                if (jpg == null) { _armazem.ApagarFoto(tecla); return; }
                _armazem.GravarFoto(tecla, jpg);
                _versoes[tecla] = ++_conta;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } // a tecla só fica sem captura
        }
    }
}
