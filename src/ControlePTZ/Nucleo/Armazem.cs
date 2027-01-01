using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ControlePTZ.Motor;

namespace ControlePTZ.Nucleo
{
    public sealed class Cena
    {
        public string Nome { get; set; }
        /// <summary>Cena do OBS que entra na live com esta tecla. Nula: a live continua na que estiver.</summary>
        public string Obs { get; set; }
    }

    public sealed class Presets
    {
        /// <summary>Número da tecla → nome. Os arquivos até a 1.2 têm também um emoji, que é ignorado.</summary>
        public Dictionary<string, Cena> Cenas { get; set; } = new Dictionary<string, Cena>();

        /// <summary>Modelo da câmera → número da tecla → posição. Outra câmera tem outros números.</summary>
        public Dictionary<string, Dictionary<string, Posicao>> Posicoes { get; set; } = new Dictionary<string, Dictionary<string, Posicao>>();
    }

    /// <summary>A ligação com o OBS. Só existe depois que a pessoa liga.</summary>
    public sealed class ConfigObs
    {
        public const int PortaPadrao = 4455;
        /// <summary>Cifrada pelo <see cref="Cofre"/>. Vazia: o OBS não pede senha.</summary>
        public string Senha { get; set; }
        public int Porta { get; set; } = PortaPadrao;
        /// <summary>Esconder de quem assiste a câmera girando, com outra cena no ar ou com a imagem parada.</summary>
        public bool Segura { get; set; } = true;
        public bool Cobre { get; set; }
        /// <summary>A cena que cobre o giro. Continua lembrada quando a pessoa passa para a imagem parada.</summary>
        public string Cobertura { get; set; }
        /// <summary>Abrir o OBS quando este programa abrir.</summary>
        public bool Junto { get; set; }
        /// <summary>Câmera do OBS escolhida na mão. Nulo: o programa acha.</summary>
        public string Fonte { get; set; }
        /// <summary>Quanto esperar depois que a câmera chega: pouco, normal ou mais.</summary>
        public int Folga { get; set; } = 1;
    }

    public sealed class Config
    {
        public int Velocidade { get; set; } = 1;
        public bool Fixa { get; set; }
        /// <summary>Câmera escolhida na lista, ou "auto".</summary>
        public string Camera { get; set; } = MotorCamera.Automatica;
        public string UltimaChave { get; set; }
        /// <summary>Último endereço VISCA pela rede, para alternar com o USB sem digitar de novo.</summary>
        public string Rede { get; set; }
        public Dictionary<string, Dictionary<string, int>> Ajustes { get; set; } = new Dictionary<string, Dictionary<string, int>>();
        public Dictionary<string, string> Imagem { get; set; } = new Dictionary<string, string>();
        /// <summary>Modelo da câmera → eixos em que a seta sai ao contrário: "x", "y" ou "xy".</summary>
        public Dictionary<string, string> Trocados { get; set; } = new Dictionary<string, string>();
        /// <summary>Modelos que aceitam o comando de girar e não saem do lugar: neles a seta já começa por posição.</summary>
        public List<string> PorPosicao { get; set; } = new List<string>();
        /// <summary>Modelo da câmera → o comando que a faz girar, e dar zoom, sem parar a cada passo.</summary>
        public Dictionary<string, JeitoDaCamera> Jeitos { get; set; } = new Dictionary<string, JeitoDaCamera>();
        public ConfigObs Obs { get; set; }
        /// <summary>Janela pequena, só com as cenas.</summary>
        public bool Compacto { get; set; }
        /// <summary>Versão nova cujo aviso a pessoa dispensou.</summary>
        public string VersaoDispensada { get; set; }
    }

    /// <summary>
    /// Guarda os arquivos de um jeito que sobrevive a queda de energia: escreve ao lado, troca de uma vez
    /// e mantém as últimas versões em "copias".
    /// </summary>
    public sealed class Armazem
    {
        private const int Copias = 5;
        private readonly string _pasta;

        public Armazem(string pasta) => _pasta = pasta;

        /// <summary>O que contar à pessoa se algum arquivo estava estragado.</summary>
        public string Aviso { get; private set; }

        public T Ler<T>(string nome) where T : class
        {
            string principal = Principal(nome);
            if (!File.Exists(principal) && !File.Exists(Copia(nome, 1))) return null;
            T valor = Tentar<T>(principal);
            if (valor != null) return valor;

            if (File.Exists(principal)) File.Copy(principal, Path.Combine(_pasta, nome + "-estragado.json"), true);
            for (int i = 1; i <= Copias; i++)
            {
                valor = Tentar<T>(Copia(nome, i));
                if (valor == null) continue;
                File.Copy(Copia(nome, i), principal, true);
                Aviso = $"O arquivo {nome}.json estava estragado. Usei a cópia de segurança anterior.";
                return valor;
            }
            Aviso = $"O arquivo {nome}.json estava estragado e não havia cópia boa. Será preciso gravar de novo.";
            return null;
        }

        public void Gravar(string nome, object valor)
        {
            Directory.CreateDirectory(_pasta);
            string principal = Principal(nome), novo = principal + ".novo";
            byte[] dados = Encoding.UTF8.GetBytes(Json.Escrever(valor));
            using (var arquivo = new FileStream(novo, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                arquivo.Write(dados, 0, dados.Length);
                arquivo.Flush(true);
            }
            if (!File.Exists(principal)) { File.Move(novo, principal); return; }

            Directory.CreateDirectory(Path.GetDirectoryName(Copia(nome, 1)));
            for (int i = Copias - 1; i >= 1; i--)
                if (File.Exists(Copia(nome, i))) File.Copy(Copia(nome, i), Copia(nome, i + 1), true);
            File.Replace(novo, principal, Copia(nome, 1));
        }

        /// <summary>O nome de cada foto guardada e quando ela foi tirada.</summary>
        public Dictionary<string, DateTime> Fotos() =>
            Directory.Exists(PastaDasFotos) ? Directory.GetFiles(PastaDasFotos, "*.jpg").ToDictionary(Path.GetFileNameWithoutExtension, File.GetLastWriteTime) : new Dictionary<string, DateTime>();

        public void GravarFoto(string nome, byte[] jpg)
        {
            Directory.CreateDirectory(PastaDasFotos);
            string nova = Foto(nome) + ".novo";
            File.WriteAllBytes(nova, jpg);
            File.Delete(Foto(nome));
            File.Move(nova, Foto(nome));
        }

        public void ApagarFoto(string nome) => File.Delete(Foto(nome));

        /// <param name="pedida">O nome da foto. A tela põe a versão depois do sinal de interrogação.</param>
        /// <returns>Nulo se ela não existe.</returns>
        public byte[] LerFoto(string pedida)
        {
            string nome = (pedida ?? "").Split('?')[0];
            try { return nome != "" && nome == Path.GetFileName(nome) && File.Exists(Foto(nome)) ? File.ReadAllBytes(Foto(nome)) : null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return null; }
        }

        private string PastaDasFotos => Path.Combine(_pasta, "fotos");
        private string Foto(string nome) => Path.Combine(PastaDasFotos, nome + ".jpg");

        private string Principal(string nome) => Path.Combine(_pasta, nome + ".json");
        private string Copia(string nome, int numero) => Path.Combine(_pasta, "copias", $"{nome}-{numero}.json");

        private static T Tentar<T>(string caminho) where T : class
        {
            try { return File.Exists(caminho) ? Json.Ler<T>(File.ReadAllText(caminho)) : null; }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is IOException) { return null; }
        }
    }
}
