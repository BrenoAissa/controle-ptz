using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace ControlePTZ.Windows
{
    /// <summary>O OBS instalado neste computador.</summary>
    internal static class ProgramaObs
    {
        private const string DentroDaPasta = @"bin\64bit\obs64.exe";

        /// <summary>O instalador dele e o da Steam anotam a pasta no mesmo lugar do registro do Windows.</summary>
        public static IEnumerable<string> Lugares()
        {
            foreach (RegistryView visao in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                using (RegistryKey maquina = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, visao))
                using (RegistryKey obs = maquina.OpenSubKey(@"SOFTWARE\OBS Studio"))
                    if (obs?.GetValue("") is string pasta) yield return Path.Combine(pasta, DentroDaPasta);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio", DentroDaPasta);
        }

        /// <returns>O que contar à pessoa. Nulo: está abrindo, ou já estava aberto e ninguém perguntou.</returns>
        public static string Abrir(IEnumerable<string> lugares, bool pediram)
        {
            Process[] abertos = Process.GetProcessesByName("obs64");
            foreach (Process p in abertos) p.Dispose();
            if (abertos.Length > 0) return pediram ? "O OBS já está aberto. Falta ativar o servidor WebSocket nele." : null;
            string onde = lugares.FirstOrDefault(File.Exists);
            if (onde == null) return "Não achei o OBS neste computador.";
            try
            {
                Process.Start(new ProcessStartInfo(onde) { WorkingDirectory = Path.GetDirectoryName(onde), UseShellExecute = true })?.Dispose();
                return null;
            }
            catch (Win32Exception) { return "O Windows não deixou abrir o OBS."; }
        }
    }
}
