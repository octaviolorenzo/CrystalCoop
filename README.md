# CrystalCoop

Mod de co-op local para **Crystal Project**: agrega un segundo jugador con su propio mando.

## Instalación

1. Bajá `CrystalCoop-0.7.0.zip` desde [Releases](../../releases) y descomprimilo en la carpeta del juego, al lado de `Crystal Project.exe`.
   (Steam: clic derecho en el juego > Administrar > Ver archivos locales.)
2. En Steam, abrí las propiedades del juego > General > Opciones de lanzamiento y pegá:
   ```
   "<carpeta del juego>\CrystalCoop.exe" %command%
   ```
3. Jugá normalmente. En el menú de pausa tiene que aparecer la opción **Co-op**.

Para desinstalarlo, borrá esa línea de las opciones de lanzamiento.

## Uso

- Pausa > **Co-op**: repartí los personajes entre P1 y P2 y elegí el control de cada uno.
- **Start** en el mando del P2 lo trae al lado del P1.
- Solo se admiten mandos XInput (Xbox o compatibles).

## Compilar

Copiá `FNA.dll` del juego a `src/lib/` y ejecutá `dotnet build -c Release` en `src/`.
