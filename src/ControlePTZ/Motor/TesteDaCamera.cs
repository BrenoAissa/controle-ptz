using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace ControlePTZ.Motor
{
    /// <summary>
    /// Mexe em cada função e confere o resultado pela posição que a própria câmera informa.
    /// O relatório sai em português e serve para diagnosticar de longe.
    /// </summary>
    internal sealed class TesteDaCamera
    {
        private readonly ICamera _camera;
        private readonly Movimentador _mov;
        private readonly StringBuilder _resultado = new StringBuilder(), _medidas = new StringBuilder();
        private readonly IEnumerator<int> _passos;
        private long _agora, _proximo;
        private int _paradasRuins, _paradasBoas;

        public TesteDaCamera(ICamera camera, Movimentador movimentador, long agora)
        {
            _camera = camera;
            _mov = movimentador;
            _agora = _proximo = agora;
            _passos = Roteiro().GetEnumerator();
        }

        public double Progresso { get; private set; }
        public string Agora { get; private set; } = "Começando";

        /// <returns>Falso quando o teste terminou.</returns>
        public bool Avancar(long agora)
        {
            _agora = agora;
            while (agora >= _proximo)
            {
                if (!_passos.MoveNext()) return false;
                _proximo = agora + _passos.Current;
            }
            return true;
        }

        public string Relatorio() => $"Teste da câmera: {_camera.Nome}\n\n{_resultado}\nMedidas\n{_medidas}\nDetalhes técnicos\n{_camera.Detalhes()}";

        private IEnumerable<int> Roteiro()
        {
            Recursos r = _camera.Recursos;
            var origem = new Posicao { Pan = Ler(Eixo.Pan), Tilt = Ler(Eixo.Tilt), Zoom = Ler(Eixo.Zoom) };

            Etapa(0.02, "Medindo a conversa com a câmera");
            MedirLeitura();
            yield return 200;

            Etapa(0.05, "Vendo como ela anda");
            foreach (int ms in DescobrirComoAnda()) yield return ms;
            Etapa(0.07, "Procurando o giro sem parar");
            foreach (int ms in ProcurarSemParar(zoom: false)) yield return ms;
            Etapa(0.1, "Girando para os lados");
            foreach (int ms in TestarEixo(Eixo.Pan, "Lados", 0.5)) yield return ms;
            Etapa(0.25, "Subindo e descendo");
            foreach (int ms in TestarEixo(Eixo.Tilt, "Cima e baixo", 0.5)) yield return ms;
            if (_paradasBoas + _paradasRuins == 0) Linha("[ATENÇÃO] Parada: veja na imagem se a câmera parou sempre que o movimento acabou.");
            else Linha(_paradasRuins == 0 ? "[OK] Parada: parou em todas as vezes." : $"[FALHOU] Parada: continuou andando em {_paradasRuins} de {_paradasRuins + _paradasBoas} vezes.");

            Etapa(0.4, "Procurando o zoom sem parar");
            foreach (int ms in ProcurarSemParar(zoom: true)) yield return ms;
            Etapa(0.45, "Aproximando e abrindo o zoom");
            if (r.Zoom == null) Linha(r.VelocidadeZoom > 0 ? "[ATENÇÃO] Zoom: tem comando, mas a câmera não informa o valor." : "[FALHOU] Zoom: esta câmera não tem zoom por esta conexão.");
            else
            {
                double fracao = Movimentador.FracaoDoZoom(r.Zoom, origem.Zoom ?? r.Zoom.Min);
                int alvo = r.Zoom.Ajustar(Movimentador.ZoomDaFracao(r.Zoom, fracao > 0.5 ? fracao - 0.35 : fracao + 0.35));
                _mov.Ir(new Posicao { Zoom = alvo }, _agora);
                long inicio = _agora;
                foreach (int ms in Chegar()) yield return ms;
                int? chegou = Ler(Eixo.Zoom);
                Linha(Perto(chegou, alvo, r.Zoom) ? $"[OK] Zoom: de {origem.Zoom} a {chegou}." : $"[FALHOU] Zoom: pedi {alvo} e a câmera ficou em {Mostrar(chegou)}.");
                Medida($"zoom até {alvo}: {_agora - inicio} ms até a câmera confirmar");
            }

            Etapa(0.6, "Indo e voltando entre dois presets");
            foreach (int ms in TestarPresets(origem)) yield return ms;

            Etapa(0.85, "Conferindo foco e brilho");
            foreach (int ms in TestarFoco()) yield return ms;
            foreach (int ms in TestarBrilho()) yield return ms;

            Etapa(0.93, "Voltando para onde estava");
            _mov.Ir(origem, _agora);
            foreach (int ms in Chegar()) yield return ms;
            if (_mov.PorPosicao) Medida("as setas andam por posição, porque a câmera aceita o comando de girar e não sai do lugar");
            Etapa(1, "Pronto");
        }

        /// <summary>
        /// Há câmera que aceita o comando de girar e não sai do lugar. O programa só nota isso depois de segurar um pouco,
        /// e as medidas precisam valer para o jeito que funciona.
        /// </summary>
        private IEnumerable<int> DescobrirComoAnda()
        {
            Recursos r = _camera.Recursos;
            if (_mov.AndaPorPosicao != null || (r.Pan == null && r.Tilt == null)) yield break;
            bool lados = r.Pan != null;
            double forca = 0.5 * SentidoLivre(lados ? Eixo.Pan : Eixo.Tilt);
            for (int t = 0; t < 5000 && _mov.AndaPorPosicao == null; t += 100)
            {
                _mov.Mover(lados ? forca : 0, lados ? 0 : forca, 0, _agora);
                yield return 100;
            }
            _mov.Parar(_agora);
            yield return 900;
        }

        /// <summary>Quem anda por posição anda em passos. Aqui cada um dos outros comandos tem sua vez, e o que funcionar fica valendo.</summary>
        private IEnumerable<int> ProcurarSemParar(bool zoom)
        {
            bool Falta() => zoom ? _mov.FaltaTentarZoom : _mov.FaltaTentarGiro;
            if (!Falta()) yield break;
            Recursos r = _camera.Recursos;
            bool lados = r.Pan != null && r.VelocidadePan > 0;
            double forca = zoom ? 0.5 : 0.5 * SentidoLivre(lados ? Eixo.Pan : Eixo.Tilt);
            _mov.ComPressa = true;
            for (int vez = 0; vez < 14 && Falta(); vez++, forca = -forca)
            {
                for (int t = 0; t < 1900 && Falta(); t += 100)
                {
                    _mov.Mover(zoom || !lados ? 0 : forca, zoom || lados ? 0 : forca, zoom ? forca : 0, _agora);
                    yield return 100;
                }
                _mov.Parar(_agora);
                yield return 700;
            }
            _mov.ComPressa = false;
            string nome = zoom ? "Zoom sem parar" : "Giro sem parar", comando = zoom ? _mov.ZoomQueAnda : _mov.GiroQueAnda;
            if (comando == null) yield break;
            if (comando != Movimentador.Nenhum) Linha($"[OK] {nome}: funciona ({comando}).");
            else Linha($"[ATENÇÃO] {nome}: a câmera não obedeceu a nenhum dos comandos. {(zoom ? "O zoom vai de valor em valor." : "As setas andam em passos curtos. Pelo cabo de rede (VISCA) o giro é contínuo.")}");
        }

        /// <summary>Para onde há espaço: perto do fim do curso, a câmera não teria como andar.</summary>
        private int SentidoLivre(Eixo eixo)
        {
            Faixa faixa = _camera.Recursos.FaixaDe(eixo);
            return faixa != null && Ler(eixo) > faixa.Max - (faixa.Max - faixa.Min) * 0.2 ? -1 : 1;
        }

        private IEnumerable<int> TestarEixo(Eixo eixo, string nome, double forca)
        {
            Recursos r = _camera.Recursos;
            Faixa faixa = r.FaixaDe(eixo);
            bool porVelocidade = (eixo == Eixo.Pan ? r.VelocidadePan : r.VelocidadeTilt) > 0;
            if (faixa == null && !porVelocidade) { Linha($"[FALHOU] {nome}: esta câmera não tem este movimento por esta conexão."); yield break; }

            int primeiro = SentidoLivre(eixo);
            var andou = new List<int?>();
            foreach (int sentido in new[] { primeiro, -primeiro })
            {
                int? antes = Ler(eixo);
                for (int t = 0; t < 900; t += 100)
                {
                    _mov.Mover(eixo == Eixo.Pan ? sentido * forca : 0, eixo == Eixo.Tilt ? sentido * forca : 0, 0, _agora);
                    yield return 100;
                }
                _mov.Parar(_agora);
                yield return 900;
                int? parou = Ler(eixo);
                yield return 600;
                int? depois = Ler(eixo);
                andou.Add(antes == null || parou == null ? null : (parou - antes) * sentido);
                if (porVelocidade && parou != null && depois != null)
                {
                    if (Math.Abs(depois.Value - parou.Value) > Math.Max(1, faixa.Passo)) _paradasRuins++; else _paradasBoas++;
                }
                Medida($"{nome.ToLowerInvariant()}, sentido {sentido:+0;-0}: antes {Mostrar(antes)}, ao parar {Mostrar(parou)}, depois {Mostrar(depois)}");
            }
            if (andou[0] == null || andou[1] == null) Linha($"[ATENÇÃO] {nome}: mandei o comando, mas a câmera não informa a posição. Confira na imagem se ela se mexeu.");
            else if (andou[0] > 0 && andou[1] > 0) Linha($"[OK] {nome}: andou {andou[0]} e voltou {andou[1]}.");
            else if (andou[0] < 0 && andou[1] < 0) Linha($"[FALHOU] {nome}: andou para o lado contrário.");
            else Linha($"[FALHOU] {nome}: a posição quase não mudou ({andou[0]} e {andou[1]}). Veja na imagem se ela se mexeu.");
        }

        private IEnumerable<int> TestarPresets(Posicao origem)
        {
            Recursos r = _camera.Recursos;
            if (origem.Pan == null && origem.Tilt == null)
            {
                Linha(r.PresetsNaCamera ? "[ATENÇÃO] Presets: guardados na memória da câmera. Teste gravando um número."
                    : "[FALHOU] Presets: a câmera não informa a posição pelo USB. Só por VISCA.");
                yield break;
            }
            Posicao a = Deslocar(origem, 0.12), b = Deslocar(origem, -0.12);
            var lidas = new List<Posicao>();
            foreach (Posicao destino in new[] { a, b, a })
            {
                long inicio = _agora;
                _mov.Ir(destino, _agora);
                foreach (int ms in Chegar()) yield return ms;
                yield return 500;
                lidas.Add(new Posicao { Pan = Ler(Eixo.Pan), Tilt = Ler(Eixo.Tilt) });
                Medida($"preset em {Mostrar(destino.Pan)}/{Mostrar(destino.Tilt)}: {_agora - inicio - 500} ms, ficou em {Mostrar(lidas[lidas.Count - 1].Pan)}/{Mostrar(lidas[lidas.Count - 1].Tilt)}");
            }
            int erro = Math.Max(Diferenca(lidas[0].Pan, lidas[2].Pan), Diferenca(lidas[0].Tilt, lidas[2].Tilt));
            bool foi = Perto(lidas[2].Pan, a.Pan, r.Pan) && Perto(lidas[2].Tilt, a.Tilt, r.Tilt) && !(Perto(lidas[1].Pan, a.Pan, r.Pan) && Perto(lidas[1].Tilt, a.Tilt, r.Tilt));
            if (!foi) Linha("[FALHOU] Presets: a câmera não chegou à posição pedida.");
            else Linha($"[OK] Presets: foi, voltou e parou no mesmo lugar (diferença {erro}).");
        }

        private IEnumerable<int> TestarFoco()
        {
            if (!_camera.Recursos.FocoAutomatico) { Linha("[FALHOU] Foco: esta câmera não tem foco automático por esta conexão."); yield break; }
            bool? antes = _camera.LerFocoAutomatico();
            _camera.FocoAutomatico(antes == false);
            yield return 300;
            bool? trocado = _camera.LerFocoAutomatico();
            _camera.FocoAutomatico(antes != false);
            yield return 300;
            bool? depois = _camera.LerFocoAutomatico();
            Linha(antes != null && trocado == !antes && depois == antes ? "[OK] Foco: automático liga e desliga." : "[FALHOU] Foco: a câmera não obedeceu a troca para manual.");
        }

        private IEnumerable<int> TestarBrilho()
        {
            Faixa faixa = _camera.Recursos.Brilho;
            if (faixa == null) { Linha("[FALHOU] Brilho: esta câmera não tem brilho por esta conexão."); yield break; }
            int antes = _camera.LerAjuste(Ajuste.Brilho) ?? faixa.Padrao;
            int passo = Math.Max(Math.Max(1, faixa.Passo), (faixa.Max - faixa.Min) / 14);
            int novo = faixa.Ajustar(antes + passo > faixa.Max ? antes - passo : antes + passo);
            _camera.Ajustar(Ajuste.Brilho, novo);
            yield return 300;
            int? lido = _camera.LerAjuste(Ajuste.Brilho);
            _camera.Ajustar(Ajuste.Brilho, antes);
            yield return 300;
            Linha(lido == novo && _camera.LerAjuste(Ajuste.Brilho) == antes ? $"[OK] Brilho: de {faixa.Min} a {faixa.Max}." : "[FALHOU] Brilho: a câmera não guardou o valor.");
        }

        private IEnumerable<int> Chegar()
        {
            for (int t = 0; t < 26000 && _mov.Viajando; t += 100) yield return 100;
        }

        private void MedirLeitura()
        {
            Recursos r = _camera.Recursos;
            Eixo eixo = r.Zoom != null ? Eixo.Zoom : r.Pan != null ? Eixo.Pan : Eixo.Foco;
            if (r.FaixaDe(eixo) == null) return;
            Stopwatch relogio = Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) _camera.Ler(eixo);
            Medida($"cada leitura leva {relogio.Elapsed.TotalMilliseconds / 10:0.0} ms");
        }

        private Posicao Deslocar(Posicao origem, double parte) => new Posicao
        {
            Pan = Deslocar(origem.Pan, _camera.Recursos.Pan, parte),
            Tilt = Deslocar(origem.Tilt, _camera.Recursos.Tilt, parte)
        };

        private static int? Deslocar(int? valor, Faixa faixa, double parte) => valor == null || faixa == null ? (int?)null : faixa.Ajustar(valor.Value + parte * (faixa.Max - faixa.Min));

        private int? Ler(Eixo eixo) => _camera.Recursos.FaixaDe(eixo) == null ? null : _camera.Ler(eixo);
        private static bool Perto(int? a, int? b, Faixa faixa) => faixa == null || b == null || (a != null && Math.Abs(a.Value - b.Value) <= Movimentador.Tolerancia(faixa));
        private static int Diferenca(int? a, int? b) => a == null || b == null ? 0 : Math.Abs(a.Value - b.Value);
        private static string Mostrar(int? valor) => valor?.ToString() ?? "sem leitura";
        private void Etapa(double progresso, string texto) { Progresso = progresso; Agora = texto; }
        private void Linha(string texto) => _resultado.Append(texto).Append('\n');
        private void Medida(string texto) => _medidas.Append("- ").Append(texto).Append('\n');
    }
}
