# CrystalCoop

Mod de co-op local para **Crystal Project**: agrega un segundo jugador con su propio mando.

## Instalación

1. Bajá `CrystalCoop-0.8.5.zip` desde [Releases](../../releases) y descomprimilo en la carpeta del juego, al lado de `Crystal Project.exe`.
   (Steam: clic derecho en el juego > Administrar > Ver archivos locales.)
2. En Steam, abrí las propiedades del juego > General > Opciones de lanzamiento y pegá:
   ```
   "<carpeta del juego>\CrystalCoop.exe" %command%
   ```
3. Jugá normalmente. En el menú de pausa tiene que aparecer la opción **Co-op**.

Para desinstalarlo, borrá esa línea de las opciones de lanzamiento.

## Uso

- **F9**, o los dos sticks apretados (**L3+R3**) en cualquier mando: prende y apaga el co-op, también en combate. Está también en Pausa > **Co-op**.
- Pausa > **Co-op**: repartí los personajes entre P1 y P2 y elegí el control de cada uno.
- **Start** en el mando del P2 abre el menú de pausa, y **Y** lo trae al lado del P1 (en teclado: Escape y C).
- Si el P1 monta un animal que da un NPC (rentado), el P2 monta el mismo. Termina para los dos cuando el P1 se baja.
- Monturas propias del P2, si el grupo tiene el instrumento: **X** quintar, **LB** íbice, **RB** búho, **Back** salmón
  (en teclado: F, Q, E y Tab). El mismo botón lo baja.
- **R** en el teclado: el P1 monta el quintar de la flauta (Quintar Flute) y se baja, sin abrir el menú. Se cambia con `QuintarKey` en `CrystalCoop.ini`.
- **F1** en el teclado: lo mismo con el íbice de la campana (Ibek Bell). Se cambia con `IbekKey`.
- **F2**: lo mismo con el búho del tambor (Owl Drum). Se cambia con `OwlKey`.
- **F3**: lo mismo con el quintar dorado del grupo, si ya nació y tienen la Quintar Ocarina. Se cambia con `GoldQuintarKey`.
- El menú de uso rápido (F) lo maneja solo el P1.
- Solo se admiten mandos XInput (Xbox o compatibles).

## Compilar

Copiá `FNA.dll` del juego a `src/lib/` y ejecutá `dotnet build -c Release` en `src/`.
