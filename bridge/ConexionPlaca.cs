using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Threading;

sealed class Orden
{
    readonly string id;
    readonly Stopwatch reloj = Stopwatch.StartNew();
    public readonly byte[] Datos;

    public Orden(object id, byte[] datos)
    {
        string valor = Convert.ToString(id, CultureInfo.InvariantCulture);
        this.id = string.IsNullOrEmpty(valor) ? "-" : valor.Substring(0, Math.Min(64, valor.Length)).Replace('\r', ' ').Replace('\n', ' ');
        Datos = datos;
    }

    public string Resultado(string resultado)
    {
        int longitud = Datos == null ? 0 : Datos.Length;
        string tipo = longitud == 0 ? "-" : "0x" + Datos[0].ToString("X2");
        return "write id=" + id + " tipo=" + tipo + " tamaño=" + longitud + " duración=" + reloj.ElapsedMilliseconds + " ms: " + resultado;
    }
}

sealed class ConexionPlaca
{
    const int SilencioMs = 3000;
    const int GraciaMs = 30000;
    const int ReintentoMs = 1000;
    const int PausaTrasCierreMs = 200;
    const int EsperaMuestraReaperturaMs = 2300;
    const int LimiteLineasPorMinuto = 3;
    const int LimiteBytesLinea = 160;
    const int MaxOrdenes = 4;
    static readonly object reservasLock = new object();
    static readonly Dictionary<string, ConexionPlaca> reservas = new Dictionary<string, ConexionPlaca>(StringComparer.OrdinalIgnoreCase);

    readonly string puerto;
    readonly Action<string> detalle, log, cerrarSesion;
    readonly Func<ConexionPlaca, byte[], bool> enviar;
    readonly object estadoLock = new object();
    readonly object puertoLock = new object();
    readonly object colaLock = new object();
    readonly Queue<Orden> ordenes = new Queue<Orden>(MaxOrdenes);
    readonly Queue<long> lineasRegistradas = new Queue<long>(LimiteLineasPorMinuto);
    readonly ManualResetEventSlim cancelada = new ManualResetEventSlim();
    readonly ManualResetEventSlim aperturaLista = new ManualResetEventSlim();
    readonly ManualResetEventSlim puertoLiberado = new ManualResetEventSlim();
    readonly Stopwatch reloj = Stopwatch.StartNew();
    Thread lector, escritor, notificador;
    string errorApertura;
    SerialPort serie;
    bool reabrir, recibioMuestra, avisoFirmware;
    long ultimoValido;
    long inicioGracia = -1;
    volatile byte[] ultimo = new byte[10];
    public volatile bool Suscrita;

    int cValidas, cInvalidas, cEnviadas, cLatidos, maxHueco, cEscritas, cPerdidas;

    public ConexionPlaca(string puerto, Action<string> detalle, Action<string> log,
        Func<ConexionPlaca, byte[], bool> enviar, Action<string> cerrarSesion)
    {
        this.puerto = puerto;
        this.detalle = detalle;
        this.log = log;
        this.enviar = enviar;
        this.cerrarSesion = cerrarSesion;
    }

    public string Nombre { get { return puerto; } }
    public bool Cancelada { get { return cancelada.IsSet; } }
    public byte[] Ultimo { get { return ultimo; } }

    public string Abrir()
    {
        if (Cancelada) return "La conexión a " + puerto + " fue cancelada.";
        if (!Program.Simular)
        {
            string error = ReservarPuerto();
            if (error != null) return error;
        }
        lector = Program.Iniciar(Program.Simular ? (ThreadStart)Simular : LeerSerie);
        if (!aperturaLista.Wait(2200)) return "Se agotó el plazo al abrir " + puerto + ".";
        if (errorApertura != null) return errorApertura;
        if (Cancelada) return "La conexión a " + puerto + " fue cancelada.";
        escritor = Program.Iniciar(EscribirOrdenes);
        notificador = Program.Iniciar(Notificar);
        return null;
    }

    string ReservarPuerto()
    {
        ConexionPlaca anterior;
        lock (reservasLock)
        {
            reservas.TryGetValue(puerto, out anterior);
            if (anterior == null)
            {
                reservas.Add(puerto, this);
                return null;
            }
        }
        // Dar tiempo a que venza un envío bloqueado y se cierre el COM.
        const int plazo = Sesion.PlazoRedMs + 400;
        Stopwatch espera = Stopwatch.StartNew();
        if (!anterior.cancelada.Wait(plazo) ||
            !anterior.puertoLiberado.Wait(Math.Max(0, plazo - (int)espera.ElapsedMilliseconds)))
            return "El puerto " + puerto + " sigue en uso.";
        lock (reservasLock)
        {
            if (reservas.ContainsKey(puerto)) return "El puerto " + puerto + " está en uso.";
            reservas.Add(puerto, this);
            return null;
        }
    }

    public void Cancelar()
    {
        cancelada.Set();
        lock (colaLock) Monitor.PulseAll(colaLock);
    }

    public bool EsperarFin(int plazo)
    {
        Stopwatch espera = Stopwatch.StartNew();
        foreach (Thread hilo in new[] { lector, escritor, notificador })
            if (hilo != null && !hilo.Join(Math.Max(0, plazo - (int)espera.ElapsedMilliseconds))) return false;
        return true;
    }

    public void Encolar(Orden orden)
    {
        Orden descartada = null;
        string causa = "cola llena, descartada la más antigua";
        lock (colaLock)
        {
            if (Cancelada)
            {
                descartada = orden;
                causa = "conexión cancelada";
            }
            else
            {
                if (ordenes.Count == MaxOrdenes) descartada = ordenes.Dequeue();
                ordenes.Enqueue(orden);
                Monitor.Pulse(colaLock);
            }
        }
        if (descartada != null) RegistrarOrden(descartada, causa, false);
    }

    void RegistrarOrden(Orden orden, string resultado, bool escrita)
    {
        if (escrita) Interlocked.Increment(ref cEscritas);
        else Interlocked.Increment(ref cPerdidas);
        detalle(orden.Resultado(resultado));
    }

    void EscribirOrdenes()
    {
        try
        {
            while (true)
            {
                Orden orden;
                lock (colaLock)
                {
                    while (ordenes.Count == 0 && !Cancelada) Monitor.Wait(colaLock);
                    if (Cancelada) break;
                    orden = ordenes.Dequeue();
                }
                if (Program.Simular)
                {
                    RegistrarOrden(orden, "aceptada en modo simulado", true);
                    continue;
                }

                StringBuilder linea = new StringBuilder("W", 2 + orden.Datos.Length * 2);
                foreach (byte b in orden.Datos) linea.Append(b.ToString("x2"));
                linea.Append('\n');
                string resultado = "puerto en recuperación o conexión cancelada";
                bool escrita = false;
                lock (puertoLock)
                {
                    if (!Cancelada && serie != null && !ReaperturaPendiente())
                    {
                        try
                        {
                            serie.Write(linea.ToString());
                            escrita = true;
                            resultado = "enviada al COM";
                        }
                        catch (Exception e)
                        {
                            resultado = e.GetType().Name + ": " + e.Message;
                            FalloSerie("escritura: " + resultado);
                        }
                    }
                }
                RegistrarOrden(orden, resultado, escrita);
            }
        }
        finally
        {
            Orden[] pendientes;
            lock (colaLock)
            {
                pendientes = ordenes.ToArray();
                ordenes.Clear();
            }
            foreach (Orden pendiente in pendientes)
                RegistrarOrden(pendiente, "conexión cancelada antes de escribir", false);
        }
    }

    SerialPort AbrirPuerto()
    {
        SerialPort s = new SerialPort(puerto, 115200, Parity.None, 8, StopBits.One);
        try
        {
            s.DtrEnable = true;
            s.ReadTimeout = 200;
            s.WriteTimeout = 650;
            s.Open();
            s.DiscardInBuffer();
            return s;
        }
        catch
        {
            Liberar(s);
            throw;
        }
    }

    void Liberar(SerialPort s)
    {
        if (s == null) return;
        try { s.Close(); }
        catch (Exception e) { detalle("cierre de " + puerto + ": " + e.GetType().Name + ": " + e.Message); }
        finally
        {
            try { s.Dispose(); }
            catch (Exception e) { detalle("Dispose de " + puerto + ": " + e.GetType().Name + ": " + e.Message); }
        }
    }

    void LeerSerie()
    {
        bool primera = true;
        try
        {
            while (!Cancelada)
            {
                if (!primera) detalle("Intento de reapertura de " + puerto + ".");
                SerialPort s = null;
                long intento = reloj.ElapsedMilliseconds;
                try
                {
                    lock (estadoLock) reabrir = false;
                    try { s = AbrirPuerto(); }
                    catch (UnauthorizedAccessException)
                    {
                        // Windows puede tardar un instante en liberar un COM recién cerrado.
                        detalle("Reintento de apertura de " + puerto + " tras acceso denegado.");
                        if (cancelada.Wait(180)) break;
                        s = AbrirPuerto();
                    }
                    if (Cancelada) break;
                    lock (puertoLock) serie = s;
                    if (primera)
                    {
                        lock (estadoLock) ultimoValido = reloj.ElapsedMilliseconds;
                        aperturaLista.Set();
                    }
                    else detalle("Reabierto " + puerto + "; esperando una muestra válida.");
                    LeerMuestras(s, !primera);
                }
                catch (Exception e)
                {
                    string mensaje = e.GetType().Name + ": " + e.Message;
                    if (!aperturaLista.IsSet)
                    {
                        errorApertura = "No puedo abrir " + puerto + ": " + mensaje;
                        break;
                    }
                    FalloSerie("lectura o reapertura: " + mensaje);
                }
                finally
                {
                    lock (puertoLock) serie = null;
                    Liberar(s);
                }
                primera = false;
                int espera = Math.Max(s == null ? 0 : PausaTrasCierreMs,
                    ReintentoMs - (int)(reloj.ElapsedMilliseconds - intento));
                if (cancelada.Wait(espera)) break;
            }
        }
        finally
        {
            lock (reservasLock) reservas.Remove(puerto);
            puertoLiberado.Set();
            aperturaLista.Set();
        }
    }

    bool ReaperturaPendiente()
    {
        lock (estadoLock) return reabrir;
    }

    void LeerMuestras(SerialPort s, bool probando)
    {
        byte[] bloque = new byte[256];
        byte[] linea = new byte[LimiteBytesLinea];
        int longitud = 0;
        long plazoPrueba = reloj.ElapsedMilliseconds + EsperaMuestraReaperturaMs;
        while (!Cancelada && !ReaperturaPendiente())
        {
            if (probando && reloj.ElapsedMilliseconds >= plazoPrueba)
            {
                lock (estadoLock)
                {
                    if (inicioGracia >= 0)
                    {
                        FalloSerie("puerto reabierto sin muestras válidas");
                        return;
                    }
                    probando = false;
                }
            }
            int leidos;
            try { leidos = s.Read(bloque, 0, bloque.Length); }
            catch (TimeoutException) { continue; }
            if (leidos == 0)
            {
                FalloSerie("fin del flujo serie");
                return;
            }
            for (int i = 0; i < leidos; i++)
            {
                byte b = bloque[i];
                if (b == '\n')
                {
                    if ((longitud == 21 || (longitud == 22 && linea[21] == '\r')) && linea[0] == 'S')
                        ProcesarMuestra(linea);
                    else
                    {
                        Interlocked.Increment(ref cInvalidas);
                        if (longitud > 0 && linea[0] != 'S')
                            RegistrarLineaPlaca(linea, Math.Min(longitud, linea.Length));
                    }
                    longitud = 0;
                }
                else if (longitud < linea.Length) linea[longitud++] = b;
                else longitud = linea.Length + 1;
            }
        }
    }

    void RegistrarLineaPlaca(byte[] linea, int longitud)
    {
        long ahora = reloj.ElapsedMilliseconds;
        if (lineasRegistradas.Count == LimiteLineasPorMinuto)
        {
            if (ahora - lineasRegistradas.Peek() < 60000) return;
            lineasRegistradas.Dequeue();
        }
        char[] texto = Encoding.UTF8.GetString(linea, 0, longitud).ToCharArray();
        for (int i = 0; i < texto.Length; i++)
        {
            UnicodeCategory categoria = char.GetUnicodeCategory(texto[i]);
            if (categoria == UnicodeCategory.Control || categoria == UnicodeCategory.Format ||
                categoria == UnicodeCategory.LineSeparator || categoria == UnicodeCategory.ParagraphSeparator)
                texto[i] = ' ';
        }
        string mensaje = new string(texto).Trim();
        if (mensaje.Length == 0) return;
        lineasRegistradas.Enqueue(ahora);
        detalle("la placa dice: " + mensaje);
    }

    void ProcesarMuestra(byte[] linea)
    {
        byte[] muestra = new byte[10];
        for (int i = 0; i < muestra.Length; i++)
        {
            int alto = Hex(linea[1 + i * 2]);
            int bajo = Hex(linea[2 + i * 2]);
            if (alto < 0 || bajo < 0)
            {
                Interlocked.Increment(ref cInvalidas);
                return;
            }
            muestra[i] = (byte)(alto * 16 + bajo);
        }
        GuardarMuestra(muestra);
    }

    static int Hex(byte b)
    {
        if (b >= '0' && b <= '9') return b - '0';
        if (b >= 'a' && b <= 'f') return b - 'a' + 10;
        if (b >= 'A' && b <= 'F') return b - 'A' + 10;
        return -1;
    }

    void GuardarMuestra(byte[] muestra)
    {
        lock (estadoLock)
        {
            if (Cancelada || reabrir) return;
            long ahora = reloj.ElapsedMilliseconds;
            if (inicioGracia >= 0)
            {
                log("Sale del periodo de gracia de " + puerto + " tras " + (ahora - inicioGracia) + " ms: muestra válida.");
                inicioGracia = -1;
            }
            Metricas.Maximo(ref maxHueco, (int)(ahora - ultimoValido));
            ultimoValido = ahora;
            ultimo = muestra;
            recibioMuestra = true;
            Interlocked.Increment(ref cValidas);
        }
    }

    void FalloSerie(string causa)
    {
        lock (estadoLock)
        {
            if (Cancelada) return;
            reabrir = true;
            if (inicioGracia < 0)
            {
                inicioGracia = reloj.ElapsedMilliseconds;
                log("Entra en periodo de gracia de " + puerto + " (30 s): " + causa + ".");
            }
            else detalle(puerto + " sigue en recuperación: " + causa + ".");
        }
    }

    bool VigilarPuerto()
    {
        lock (estadoLock)
        {
            if (Cancelada) return true;
            long ahora = reloj.ElapsedMilliseconds;
            if (!recibioMuestra && !avisoFirmware && ahora - ultimoValido >= SilencioMs)
            {
                avisoFirmware = true;
                log("La micro:bit de " + puerto + " no manda datos. Graba en ella scratch-cable-microbit.hex.");
            }
            if (inicioGracia < 0 && ahora - ultimoValido >= SilencioMs)
                FalloSerie("más de 3 s sin muestra válida");
            if (inicioGracia >= 0 && ahora - inicioGracia >= GraciaMs)
            {
                detalle("Sale del periodo de gracia de " + puerto + ": plazo agotado.");
                inicioGracia = -1;
                Cancelar();
                return false;
            }
            return true;
        }
    }

    void Simular()
    {
        aperturaLista.Set();
        while (!Cancelada)
        {
            long ms = reloj.ElapsedMilliseconds;
            // Una pausa al final del ciclo permite observar el latido en reposo.
            double angulo = Math.Min(ms % 6000, 4200) * (2 * Math.PI / 4200);
            short x = (short)(450 * Math.Sin(angulo));
            short y = (short)(300 * Math.Cos(angulo));
            GuardarMuestra(new byte[] { (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y,
                (byte)(ms % 3000 < 350 ? 1 : 0), 0, 0, 0, 0, 0 });
            if (cancelada.Wait(40)) break;
        }
    }

    void Notificar()
    {
        byte[] enviada = null;
        long ultimoEnvio = 0;
        try
        {
            while (!cancelada.Wait(50))
            {
                if (!Program.Simular && !VigilarPuerto())
                {
                    cerrarSesion("fallo serie definitivo en " + puerto + " tras 30 s sin recuperar muestras");
                    return;
                }
                if (!Suscrita) { enviada = null; continue; }

                byte[] muestra = ultimo;
                long ahora = reloj.ElapsedMilliseconds;
                bool cambiada = enviada == null || !IgualBytes(muestra, enviada);
                if (!cambiada && ahora - ultimoEnvio < 900) continue;
                if (!enviar(this, muestra)) continue;
                if (!cambiada)
                {
                    Interlocked.Increment(ref cLatidos);
                    detalle("notificación de latido de " + puerto + (muestra == enviada ? " sin dato nuevo." : " con muestra sin cambios."));
                }
                Interlocked.Increment(ref cEnviadas);
                enviada = muestra;
                ultimoEnvio = ahora;
            }
        }
        finally
        {
            lock (estadoLock)
                if (inicioGracia >= 0)
                    detalle("Sale del periodo de gracia de " + puerto + ": sesión cerrada.");
        }
    }

    static bool IgualBytes(byte[] a, byte[] b)
    {
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    public string Resumen()
    {
        long edad;
        lock (estadoLock) edad = reloj.ElapsedMilliseconds - ultimoValido;
        return puerto + ", placa->puente " + Interlocked.Exchange(ref cValidas, 0) +
            " válidas (+" + Interlocked.Exchange(ref cInvalidas, 0) + " otras), puente->Scratch " +
            Interlocked.Exchange(ref cEnviadas, 0) + " (" + Interlocked.Exchange(ref cLatidos, 0) +
            " latidos), mayor hueco serie " + Interlocked.Exchange(ref maxHueco, 0) +
            " ms, edad de muestra " + edad + " ms, escrituras " + Interlocked.Exchange(ref cEscritas, 0) +
            " enviadas y " + Interlocked.Exchange(ref cPerdidas, 0) + " descartadas o fallidas";
    }
}
