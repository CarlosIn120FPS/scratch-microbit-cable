using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Diagnostico
{
    const string NombreLog = "ScratchCable-log.txt";
    const string NombreLogAnterior = "ScratchCable-log-anterior.txt";
    const long MaxBytes = 20000000;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly ColaLog disco = new ColaLog(2048), pantalla = new ColaLog(128);
    static Thread hiloDisco, hiloPantalla;
    static volatile bool saliendo;
    public static string RutaLog { get; private set; }

    sealed class ColaLog
    {
        readonly Queue<string> mensajes;
        readonly int capacidad;
        int perdidos;

        public ColaLog(int capacidad)
        {
            this.capacidad = capacidad;
            mensajes = new Queue<string>(capacidad);
        }

        public void Agregar(string mensaje)
        {
            lock (mensajes)
            {
                if (mensajes.Count == capacidad) { mensajes.Dequeue(); perdidos++; }
                mensajes.Enqueue(mensaje);
                Monitor.Pulse(mensajes);
            }
        }

        public string[] Lote()
        {
            lock (mensajes)
            {
                if (mensajes.Count == 0 && !saliendo) Monitor.Wait(mensajes, 250);
                if (mensajes.Count == 0) return null;
                string[] lote = mensajes.ToArray();
                mensajes.Clear();
                if (perdidos == 0) return lote;
                Array.Resize(ref lote, lote.Length + 1);
                lote[lote.Length - 1] = "Registro: se descartaron " + perdidos + " mensajes por cola llena.";
                perdidos = 0;
                return lote;
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int tipo);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetConsoleMode(IntPtr consola, out uint modo);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleMode(IntPtr consola, uint modo);

    public static string DesactivarQuickEdit()
    {
        const int EntradaEstandar = -10;
        const uint EdicionRapida = 0x0040;
        const uint IndicadoresExtendidos = 0x0080;
        try
        {
            IntPtr entrada = GetStdHandle(EntradaEstandar);
            uint modo;
            if (GetConsoleMode(entrada, out modo) &&
                SetConsoleMode(entrada, (modo | IndicadoresExtendidos) & ~EdicionRapida) &&
                GetConsoleMode(entrada, out modo) && (modo & EdicionRapida) == 0)
                return "QuickEdit desactivado (modo de consola verificado).";
            return "QuickEdit: no se pudo desactivar o verificar (Win32 " + Marshal.GetLastWin32Error() + ").";
        }
        catch (Exception e) { return "QuickEdit: " + e.GetType().Name + ": " + e.Message; }
    }

    public static void Log(string mensaje)
    {
        Detalle(mensaje);
        pantalla.Agregar(DateTime.Now.ToString("HH:mm:ss") + "  " + mensaje);
    }

    public static void Detalle(string mensaje)
    {
        disco.Agregar(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + mensaje);
    }

    static IEnumerable<string> RutasLog()
    {
        // Primero dentro de la carpeta del programa: así basta con copiar esa carpeta para llevarse todo.
        yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "registros", NombreLog);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(docs)) yield return Path.Combine(docs, "ScratchCable", NombreLog);
        yield return Path.Combine(Path.GetTempPath(), NombreLog);
    }

    public static string BuscarLog()
    {
        foreach (string ruta in RutasLog()) if (File.Exists(ruta)) return ruta;
        return null;
    }

    public static void Iniciar()
    {
        StreamWriter fichero = null;
        foreach (string ruta in RutasLog())
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ruta));
                fichero = AbrirLog(ruta);
                RutaLog = ruta;
                break;
            }
            catch (Exception e) { Detalle("No puedo usar " + ruta + ": " + e.Message); }
        }
        hiloDisco = Program.Iniciar(delegate { EscribirDisco(fichero); });
        hiloPantalla = Program.Iniciar(EscribirPantalla);
    }

    static StreamWriter AbrirLog(string ruta)
    {
        return new StreamWriter(new FileStream(ruta, FileMode.Append, FileAccess.Write, FileShare.Read), Utf8);
    }

    static string RutaAnterior(string ruta)
    {
        return Path.Combine(Path.GetDirectoryName(ruta), NombreLogAnterior);
    }

    static void EscribirDisco(StreamWriter fichero)
    {
        if (fichero == null) return;
        Stopwatch reloj = Stopwatch.StartNew();
        long proximaRotacion = 0;
        try
        {
            while (true)
            {
                string[] lote = disco.Lote();
                if (lote == null) { if (saliendo) return; continue; }
                if (reloj.ElapsedMilliseconds >= proximaRotacion && fichero.BaseStream.Length >= MaxBytes)
                {
                    try
                    {
                        fichero.Dispose();
                        string anterior = RutaAnterior(RutaLog);
                        if (File.Exists(anterior)) File.Replace(RutaLog, anterior, null);
                        else File.Move(RutaLog, anterior);
                    }
                    catch (IOException e) { pantalla.Agregar("No se pudo rotar el registro: " + e.Message); }
                    catch (UnauthorizedAccessException e) { pantalla.Agregar("No se pudo rotar el registro: " + e.Message); }
                    fichero = ReabrirRegistro();
                    if (fichero == null) return;
                    proximaRotacion = reloj.ElapsedMilliseconds + 5000;
                }
                foreach (string linea in lote) fichero.WriteLine(linea);
                fichero.Flush();
            }
        }
        catch (Exception e) { pantalla.Agregar("Se interrumpió el registro a disco: " + e.Message); }
        finally { try { if (fichero != null) fichero.Dispose(); } catch { } }
    }

    static StreamWriter ReabrirRegistro()
    {
        do
        {
            try { return AbrirLog(RutaLog); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (saliendo) break;
            Thread.Sleep(1000);
        } while (!saliendo);
        return null;
    }

    static void EscribirPantalla()
    {
        try
        {
            while (true)
            {
                string[] lote = pantalla.Lote();
                if (lote == null) { if (saliendo) return; continue; }
                foreach (string linea in lote) Console.WriteLine(linea);
            }
        }
        catch (IOException) { }
    }

    public static void VaciarAlSalir()
    {
        saliendo = true;
        hiloDisco.Join(500);
        hiloPantalla.Join(500);
    }

    public static void LeerTeclado()
    {
        while (true)
        {
            ConsoleKey tecla;
            try { tecla = Console.ReadKey(true).Key; }
            catch (InvalidOperationException) { return; }
            catch (IOException) { return; }
            if (tecla != ConsoleKey.D) continue;
            try { Log("Diagnóstico guardado en " + CrearZip(RutaLog)); }
            catch (Exception e) { Log("No pude crear el diagnóstico: " + e.Message); }
        }
    }

    static string VersionWindows()
    {
        try
        {
            using (ManagementObjectSearcher consulta = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem"))
            using (ManagementObjectCollection resultados = consulta.Get())
                foreach (ManagementObject sistema in resultados)
                    using (sistema) return sistema["Caption"] + " " + sistema["Version"];
        }
        catch { }
        return Environment.OSVersion.ToString();
    }

    static void AñadirArchivo(ZipArchive zip, string ruta, string nombre)
    {
        using (FileStream origen = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (Stream destino = zip.CreateEntry(nombre, CompressionLevel.Optimal).Open())
        {
            // Copiar una instantánea acotada aunque el fichero siga creciendo.
            long restante = origen.Length;
            byte[] buf = new byte[8192];
            while (restante > 0)
            {
                int leidos = origen.Read(buf, 0, (int)Math.Min(buf.Length, restante));
                if (leidos == 0) break;
                destino.Write(buf, 0, leidos);
                restante -= leidos;
            }
        }
    }

    static string Ficha(string rutaLog)
    {
        StringBuilder info = new StringBuilder();
        info.AppendLine("Fecha: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        info.AppendLine("Windows: " + VersionWindows());
        info.AppendLine("Equipo: " + Environment.ProcessorCount + " hilos, .NET " + Environment.Version);
        info.AppendLine("ScratchCable: " + Program.Version + (Program.Simular ? " (modo simulado)" : ""));
        List<string> placas = Microbits.Buscar();
        info.AppendLine("Puertos COM de micro:bit: " + (placas.Count == 0 ? "ninguno" : string.Join(", ", placas)));
        info.AppendLine("Ejecutable: " + typeof(Program).Assembly.Location);
        info.AppendLine("Registro: " + (rutaLog ?? "no disponible"));
        return info.ToString();
    }

    // Deja en la carpeta del registro una ficha del sistema y el DETAILS.TXT de cada micro:bit,
    // sin que nadie tenga que pulsar nada. Se llama al arrancar y al conectar una placa.
    public static void GuardarFicha(string motivo)
    {
        string carpeta = RutaLog == null ? null : Path.GetDirectoryName(RutaLog);
        if (carpeta == null) return;
        try
        {
            File.WriteAllText(Path.Combine(carpeta, "sistema.txt"), "Motivo: " + motivo + Environment.NewLine + Ficha(RutaLog), Utf8);
            foreach (DriveInfo unidad in DriveInfo.GetDrives())
            {
                try
                {
                    if (unidad.DriveType != DriveType.Removable && unidad.DriveType != DriveType.Fixed) continue;
                    if (!unidad.IsReady || !unidad.VolumeLabel.Equals("MICROBIT", StringComparison.OrdinalIgnoreCase)) continue;
                    string detalles = Path.Combine(unidad.RootDirectory.FullName, "DETAILS.TXT");
                    if (File.Exists(detalles))
                    {
                        // DETAILS.TXT es de solo lectura en la placa y la copia hereda el atributo:
                        // hay que quitarlo para poder sobrescribirla al volver a conectar.
                        string copia = Path.Combine(carpeta, "MICROBIT-" + unidad.Name[0] + "-DETAILS.TXT");
                        if (File.Exists(copia)) File.SetAttributes(copia, FileAttributes.Normal);
                        File.Copy(detalles, copia, true);
                        File.SetAttributes(copia, FileAttributes.Normal);
                        Detalle("Copiado DETAILS.TXT de la unidad " + unidad.Name + " a la carpeta de registros.");
                    }
                }
                catch (Exception e) { Detalle("No pude copiar DETAILS.TXT de " + unidad.Name + ": " + e.Message); }
            }
        }
        catch (Exception e) { Detalle("No pude guardar la ficha del sistema: " + e.Message); }
    }

    public static string CrearZip(string rutaLog)
    {
        // El zip se queda junto al registro (carpeta registros del programa); si no hay registro, en el Escritorio.
        string escritorio = rutaLog != null ? Path.GetDirectoryName(rutaLog)
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(escritorio)) throw new IOException("Windows no indicó una carpeta para el diagnóstico.");
        string baseZip = Path.Combine(escritorio, "ScratchCable-diagnostico-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        string provisional = Path.Combine(escritorio, "ScratchCable-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (ZipArchive zip = ZipFile.Open(provisional, ZipArchiveMode.Create))
            {
                StringBuilder info = new StringBuilder(Ficha(rutaLog));
                if (rutaLog != null)
                {
                    try { AñadirArchivo(zip, rutaLog, NombreLog); }
                    catch (IOException e) { info.AppendLine("Error al copiar el registro: " + e.Message); }
                    catch (UnauthorizedAccessException e) { info.AppendLine("Error al copiar el registro: " + e.Message); }
                    string anterior = RutaAnterior(rutaLog);
                    if (File.Exists(anterior))
                    {
                        try { AñadirArchivo(zip, anterior, NombreLogAnterior); }
                        catch (Exception e) { info.AppendLine("Error al copiar el registro anterior: " + e.Message); }
                    }
                }
                foreach (DriveInfo unidad in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (unidad.DriveType != DriveType.Removable && unidad.DriveType != DriveType.Fixed) continue;
                        if (!unidad.IsReady || !unidad.VolumeLabel.Equals("MICROBIT", StringComparison.OrdinalIgnoreCase)) continue;
                        string detalles = Path.Combine(unidad.RootDirectory.FullName, "DETAILS.TXT");
                        if (File.Exists(detalles)) AñadirArchivo(zip, detalles, "MICROBIT-" + unidad.Name[0] + "/DETAILS.TXT");
                        else info.AppendLine(unidad.Name + " MICROBIT sin DETAILS.TXT.");
                    }
                    catch (Exception e) { info.AppendLine(unidad.Name + " no se pudo consultar: " + e.Message); }
                }
                using (StreamWriter sistema = new StreamWriter(zip.CreateEntry("sistema.txt").Open(), Utf8))
                    sistema.Write(info.ToString());
            }
            for (int numero = 1; ; numero++)
            {
                string rutaZip = baseZip + (numero == 1 ? "" : "-" + numero) + ".zip";
                try
                {
                    File.Move(provisional, rutaZip);
                    return rutaZip;
                }
                catch (IOException)
                {
                    if (!File.Exists(rutaZip)) throw;
                }
            }
        }
        finally
        {
            try { File.Delete(provisional); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
