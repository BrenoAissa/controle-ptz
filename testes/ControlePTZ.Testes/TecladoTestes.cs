using System.Collections.Generic;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    /// <summary>
    /// O teclado é a parte que pode mexer na câmera sem querer ou roubar teclas dos outros programas.
    /// Os códigos físicos abaixo são os do teclado de PC (scan code set 1), escritos à mão.
    /// </summary>
    public class TecladoTestes
    {
        private const int Num1 = 0x4F, Num9 = 0x49, SetaCima = 0x48, SetaDireita = 0x4D;

        private readonly CapturaTeclas _captura;
        private readonly List<string> _eventos = new List<string>();
        private long _agora = 5000;

        public TecladoTestes() => _captura = new CapturaTeclas(() => _agora) { ModoCamera = true };

        private bool Desce(int codigo, bool estendida = false, bool ctrl = false, bool alt = false, bool win = false)
            => Processa(codigo, estendida, true, ctrl, alt, win);

        private bool Sobe(int codigo, bool estendida = false, bool ctrl = false)
            => Processa(codigo, estendida, false, ctrl, false, false);

        private bool Processa(int codigo, bool estendida, bool desceu, bool ctrl, bool alt, bool win)
        {
            bool engole = _captura.Processar(codigo, estendida, desceu, ctrl || alt || win, out EventoTecla evento);
            if (evento != null) _eventos.Add((evento.Desceu ? "desce " : "sobe ") + evento.Tecla);
            return engole;
        }

        [Theory]
        [InlineData(0x52, false, Tecla.N0)]
        [InlineData(0x4F, false, Tecla.N1)]
        [InlineData(0x50, false, Tecla.N2)]
        [InlineData(0x51, false, Tecla.N3)]
        [InlineData(0x4B, false, Tecla.N4)]
        [InlineData(0x4C, false, Tecla.N5)]
        [InlineData(0x4D, false, Tecla.N6)]
        [InlineData(0x47, false, Tecla.N7)]
        [InlineData(0x48, false, Tecla.N8)]
        [InlineData(0x49, false, Tecla.N9)]
        [InlineData(0x4E, false, Tecla.Mais)]
        [InlineData(0x4A, false, Tecla.Menos)]
        [InlineData(0x37, false, Tecla.Vezes)]
        [InlineData(0x35, true, Tecla.Dividir)]
        [InlineData(0x1C, true, Tecla.Enter)]
        [InlineData(0x53, false, Tecla.Virgula)]
        [InlineData(0x48, true, Tecla.Cima)]
        [InlineData(0x50, true, Tecla.Baixo)]
        [InlineData(0x4B, true, Tecla.Esquerda)]
        [InlineData(0x4D, true, Tecla.Direita)]
        public void Teclas_do_numerico_e_setas_sao_reconhecidas_pelo_lugar(int codigo, bool estendida, Tecla esperada)
        {
            Assert.Equal(esperada, MapaTeclas.De(codigo, estendida));
        }

        [Theory]
        [InlineData(0x49, true)]   // Page Up: passa slide
        [InlineData(0x51, true)]   // Page Down: passa slide
        [InlineData(0x1C, false)]  // Enter da parte das letras
        [InlineData(0x35, false)]  // ponto e vírgula do ABNT2
        [InlineData(0x37, true)]   // Print Screen
        [InlineData(0x53, true)]   // Delete
        [InlineData(0x47, true)]   // Home
        [InlineData(0x02, false)]  // número 1 da fileira de cima
        [InlineData(0x39, false)]  // barra de espaço
        public void Teclas_vizinhas_continuam_dos_outros_programas(int codigo, bool estendida)
        {
            Assert.False(Desce(codigo, estendida));
            Assert.False(Sobe(codigo, estendida));
            Assert.Empty(_eventos);
        }

        [Fact]
        public void Com_o_modo_ligado_a_tecla_vai_so_para_a_camera()
        {
            Assert.True(Desce(Num1));
            Assert.True(Sobe(Num1));
            Assert.Equal(new[] { "desce N1", "sobe N1" }, _eventos);
        }

        [Fact]
        public void Com_o_modo_desligado_a_tecla_vai_para_o_outro_programa()
        {
            _captura.ModoCamera = false;
            Assert.False(Desce(Num1));
            Assert.False(Sobe(Num1));
            Assert.Empty(_eventos);
        }

        [Fact]
        public void Segurar_a_tecla_avisa_uma_vez_so()
        {
            Desce(SetaDireita, true);
            Assert.True(Desce(SetaDireita, true));
            Assert.True(Desce(SetaDireita, true));
            Assert.Equal(new[] { "desce Direita" }, _eventos);
        }

        [Fact]
        public void Atalho_com_Ctrl_Alt_ou_Windows_passa_direto()
        {
            Assert.False(Desce(SetaCima, true, ctrl: true));
            Assert.False(Desce(SetaDireita, true, alt: true));
            Assert.False(Desce(Num9, false, win: true));
            Assert.Empty(_eventos);
        }

        [Fact]
        public void Desligar_o_modo_com_a_seta_apertada_ainda_avisa_quando_ela_sobe()
        {
            Desce(SetaDireita, true);
            _captura.ModoCamera = false;
            Assert.True(Sobe(SetaDireita, true));
            Assert.Equal(new[] { "desce Direita", "sobe Direita" }, _eventos);
        }

        [Fact]
        public void Apertar_Ctrl_no_meio_nao_deixa_a_seta_presa()
        {
            Desce(SetaDireita, true);
            Assert.True(Sobe(SetaDireita, true, ctrl: true));
            Assert.Equal(new[] { "desce Direita", "sobe Direita" }, _eventos);
        }

        [Fact]
        public void Tecla_que_ja_estava_com_outro_programa_termina_com_ele()
        {
            _captura.ModoCamera = false;
            Desce(SetaDireita, true);
            _captura.ModoCamera = true;
            Assert.False(Desce(SetaDireita, true));
            Assert.False(Sobe(SetaDireita, true));
            Assert.Empty(_eventos);
        }

        [Fact]
        public void Enquanto_alguem_digita_um_nome_as_teclas_ficam_com_o_texto()
        {
            _captura.Digitando = true;
            Assert.False(Desce(Num1));
            Assert.False(Sobe(Num1));
            Assert.Empty(_eventos);
        }

        [Fact]
        public void Shift_e_observado_sem_ser_roubado()
        {
            Assert.False(Desce(0x2A));
            Assert.False(Sobe(0x2A));
            Assert.Equal(new[] { "desce Shift", "sobe Shift" }, _eventos);
        }

        [Fact]
        public void Num_Lock_e_observado_sem_ser_roubado_mesmo_com_o_modo_desligado()
        {
            _captura.ModoCamera = false;
            Assert.False(Desce(0x45, true));
            Assert.False(Sobe(0x45, true));
            Assert.Equal(new[] { "desce NumLock", "sobe NumLock" }, _eventos);
        }

        [Fact]
        public void Soltar_tudo_avisa_cada_tecla_presa_e_engole_a_subida_dela()
        {
            Desce(SetaDireita, true);
            Desce(Num1);
            var soltas = new List<Tecla>();
            foreach (EventoTecla e in _captura.SoltarTudo()) { Assert.False(e.Desceu); soltas.Add(e.Tecla); }
            Assert.Equal(new HashSet<Tecla> { Tecla.Direita, Tecla.N1 }, new HashSet<Tecla>(soltas));

            _eventos.Clear();
            Assert.True(Sobe(SetaDireita, true));
            Assert.Empty(_eventos);
        }

        private void Repetir(int codigo, long ms) { for (long fim = _agora + ms; _agora < fim; _agora += 33) Desce(codigo, true); }

        [Fact]
        public void Se_a_subida_se_perde_a_seta_e_solta_sozinha()
        {
            Desce(SetaDireita, true);
            Repetir(SetaDireita, 4000);
            Assert.Empty(_captura.Vigiar());

            _agora += 3000; // o Windows parou de repetir: o dedo já saiu
            Assert.Equal(Tecla.Direita, Assert.Single(_captura.Vigiar()).Tecla);
            Assert.Empty(_captura.Vigiar());

            _eventos.Clear();
            Assert.True(Desce(SetaDireita, true));
            Assert.Equal(new[] { "desce Direita" }, _eventos);
        }

        [Fact]
        public void Seta_antiga_da_diagonal_continua_valendo_sem_repeticao()
        {
            Desce(SetaDireita, true);
            _agora += 300;
            Desce(SetaCima, true);
            Repetir(SetaCima, 2000);
            Sobe(SetaCima, true);
            _agora += 6000;
            Assert.Empty(_captura.Vigiar());
            _agora += 12000;
            Assert.Equal(Tecla.Direita, Assert.Single(_captura.Vigiar()).Tecla);
        }

        [Fact]
        public void Outra_tecla_apertada_junto_rouba_a_repeticao_mas_nao_solta_a_seta()
        {
            const int LetraA = 0x1E;
            Desce(SetaDireita, true);
            Repetir(SetaDireita, 500);
            Assert.False(Desce(LetraA));
            _agora += 4000;
            Assert.Empty(_captura.Vigiar());
        }
    }
}
