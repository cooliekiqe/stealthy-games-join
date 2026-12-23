# Stealthy Games - join program

This is the code of **Stealthy Games.exe**, the small program you download from the Stealthy Games website to join the game.
All of it is in three files: [StealthyGames.cs](StealthyGames.cs) is the program, [Unpack.cs](Unpack.cs) opens the game
archive after the download, and [Files.cs](Files.cs) gets the game files. You can read them here, and you can [build it yourself](build.txt).

Would you rather open a plain text file? The website also has a script version for Windows 11. It works too, only joining is slower (it skips step 5).
A copy of it is here too: `Stealthy Games.cmd`. (Windows 10 cannot unpack the game by itself, so use the program there.)

## What it does, step by step

1. Makes the folder `%LOCALAPPDATA%\StealthyGames` and works only in there.
2. First time only: downloads two things through the website and checks each one against the
   SHA-256 fingerprint in the code. If a fingerprint does not match, it throws the file away and starts nothing.
   - a launcher program, about 21 MB. It is a free open-source program (GPL-3.0) made by someone else.
     We use it unchanged and save it as `StealthyGames.exe`.
   - the 2021 game client, about 74 MB. It is unpacked into the same folder (about 210 MB). This is not an official
     Roblox download: the makers of the launcher changed the old client so it can join private servers.
3. First time only: changes 3 bytes in the client so it does not close after a few minutes
   (a memory fix). It only does this if the file is exactly the one it expects.
4. First time only: puts the Stealthy logo pictures in the client and a shortcut on your desktop.
5. Gets the game files (pictures, shapes, animations and sounds, a bit more than 200 MB) through the website and checks every
   piece. Later it only gets the pieces that changed.
6. Starts the game and connects to it with your own join code. The launcher and the game get a home folder of their own
   in there (`home`), so the files they make stay in there too.
   While you play, the program hands those game files to the game. For that it listens on your own PC only (127.0.0.1), so
   nobody else can reach it. Everything else the game asks for goes on to the game server.

It does not ask for a password, needs no admin rights and does not install anything outside its own folder (the desktop
shortcut is the only thing it puts elsewhere). To remove it, delete that folder and the shortcut. The game may leave a few
small settings where the normal Roblox keeps them.

## Is it safe?

The code on this page does not read your Roblox login or any other personal file, and you can check that here.

The launcher and the 2021 game were made by other people. Their own home folder keeps them from coming across your files
by accident, but it is not a wall: like every program you start, they could read what your Windows user can read.
If you want to be extra careful, play from a separate Windows user without your personal logins.

## Why Windows warns you

The program is not signed. A signature costs money every year, so your browser and Windows do not know who made it
and ask you if you are sure. Read the code before you decide, or build the program yourself.

## Your own file

The website adds a few lines at the end of the program when you download it: the website's address, the place where the
game runs right now, and your own join code. The game knows you by that code, so do not share your file.

## What is not here

The game server, its scripts and the website are private and are not part of this page.

Stealthy Games is a private 18+ fan project. It is not made, approved or run by Roblox Corporation.
