using System;
using System.IO;
using System.Linq;
using ControlePTZ.Nucleo;
using Xunit;

namespace ControlePTZ.Testes
{
    internal sealed class PastaTemporaria : IDisposable
    {
        public string Caminho { get; } = Path.Combine(Path.GetTempPath(), "controle-ptz-teste-" + Guid.NewGuid().ToString("N"));
        public string De(string nome) => Path.Combine(Caminho, nome);
        public void Dispose() { if (Directory.Exists(Caminho)) Directory.Delete(Caminho, true); }
    }

    public sealed class ArmazemTestes : IDisposable
    {
        private readonly PastaTemporaria _pasta = new PastaTemporaria();
        public void Dispose() => _pasta.Dispose();

        private Armazem Abrir() => new Armazem(_pasta.Caminho);
        private static Presets Com(string nome) { var p = new Presets(); p.Cenas["1"] = new Cena { Nome = nome, Emoji = "🎤" }; return p; }

        [Fact]
        public void O_que_foi_gravado_volta_igual_com_acento_e_emoji()
        {
            Abrir().Gravar("presets", Com("Púlpito"));
            Cena cena = Abrir().Ler<Presets>("presets").Cenas["1"];
            Assert.Equal("Púlpito", cena.Nome);
            Assert.Equal("🎤", cena.Emoji);
        }

        [Fact]
        public void Primeira_vez_nao_tem_arquivo_nem_aviso()
        {
            Armazem armazem = Abrir();
            Assert.Null(armazem.Ler<Presets>("presets"));
            Assert.Null(armazem.Aviso);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"Cenas\":{\"1\":{\"Nome\":")]
        [InlineData("\0\0\0\0\0\0\0\0")]
        public void Arquivo_estragado_por_queda_de_energia_volta_pela_copia(string estrago)
        {
            Abrir().Gravar("presets", Com("Antigo"));
            Abrir().Gravar("presets", Com("Novo"));
            File.WriteAllText(_pasta.De("presets.json"), estrago);

            Armazem armazem = Abrir();
            Assert.Equal("Antigo", armazem.Ler<Presets>("presets").Cenas["1"].Nome);
            Assert.Contains("cópia", armazem.Aviso);
        }

        [Fact]
        public void Arquivo_sem_salvacao_e_guardado_para_conferencia()
        {
            Directory.CreateDirectory(_pasta.Caminho);
            File.WriteAllText(_pasta.De("presets.json"), "lixo");
            Armazem armazem = Abrir();
            Assert.Null(armazem.Ler<Presets>("presets"));
            Assert.NotNull(armazem.Aviso);
            Assert.Equal("lixo", File.ReadAllText(_pasta.De("presets-estragado.json")));
        }

        [Fact]
        public void Guarda_as_cinco_ultimas_versoes()
        {
            for (int i = 1; i <= 9; i++) Abrir().Gravar("presets", Com("versão " + i));
            Assert.Equal(5, Directory.GetFiles(_pasta.De("copias"), "presets-*.json").Length);
            Assert.Contains("versão 8", File.ReadAllText(_pasta.De(@"copias\presets-1.json")));
            Assert.Contains("versão 4", File.ReadAllText(_pasta.De(@"copias\presets-5.json")));
        }
    }
}
