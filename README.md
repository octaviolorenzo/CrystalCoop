# CrystalCoop

Mod de co-op local para **Crystal Project**: agrega un segundo jugador con su propio mando.

## Instalación

1. Bajá `CrystalCoop-0.8.1.zip` desde [Releases](../../releases) y descomprimilo en la carpeta del juego, al lado de `Crystal Project.exe`.
   (Steam: clic derecho en el juego > Administrar > Ver archivos locales.)
2. En Steam, abrí las propiedades del juego > General > Opciones de lanzamiento y pegá:
   ```
   "<carpeta del juego>\CrystalCoop.exe" %command%
   ```
3. Jugá normalmente. En el menú de pausa tiene que aparecer la opción **Co-op**.

Para desinstalarlo, borrá esa línea de las opciones de lanzamiento.

## Uso

- Pausa > **Co-op**: repartí los personajes entre P1 y P2 y elegí el control de cada uno.
- **Start** en el mando del P2 abre el menú de pausa, y **Y** lo trae al lado del P1 (en teclado: Escape y C).
- Si el P1 monta un animal que da un NPC (rentado), el P2 monta el mismo. Termina para los dos cuando el P1 se baja.
- Monturas propias del P2, si el grupo tiene el instrumento: **X** quintar, **LB** íbice, **RB** búho, **Back** salmón
  (en teclado: F, Q, E y Tab). El mismo botón lo baja.
- Solo se admiten mandos XInput (Xbox o compatibles).

## Online (versión de prueba 0.9.0)

`CrystalCoopOnline.exe` va aparte de `CrystalCoop.exe`: tiene su propia configuración, su propio registro y sus propios saves.
Cada jugador necesita su copia del juego, en la misma versión y con los mismos mods.

1. Los dos descomprimen `CrystalCoopOnline-0.9.0.zip` al lado de `Crystal Project.exe` y ponen en las opciones de lanzamiento de Steam:
   ```
   "<carpeta del juego>\CrystalCoopOnline.exe" %command%
   ```
2. Los dos entran a la misma red de Radmin VPN.
3. El anfitrión elige **Host (use my save)**. Si Windows pregunta por el firewall, hay que permitirlo.
4. El amigo escribe la IP de Radmin del anfitrión y elige **Join my friend**.
5. Cuando los dos están en el título, el anfitrión carga un save. Al amigo se le abre solo.

Cómo funciona y qué límites tiene:

- Las dos PCs corren la misma partida y solo se mandan los controles. Tu personaje responde en el momento; el otro se ve apenas después.
- Los menús y los combates esperan a los dos, así que tienen la demora de la conexión. Se puede fijar con `InputDelay` (en 1/60 s) en `CrystalCoopOnline.ini`; 0 la calcula sola.
- El anfitrión juega sobre una copia de sus saves, en la carpeta `SaveOnline`, que se crea la primera vez. Los saves normales no se modifican.
- El amigo guarda en `SaveOnlineGuest`, que se reemplaza en cada partida: el progreso que vale es el del anfitrión.
- Gráficos, sonido, controles e idioma se cambian desde el título, no durante la partida.
- Todavía no se puede empezar una partida nueva ni entrar a una ya empezada. Si se corta, el que queda puede guardar y seguir solo.

## Compilar

Copiá `FNA.dll` del juego a `src/lib/` y ejecutá `dotnet build -c Release` en `src/`.
