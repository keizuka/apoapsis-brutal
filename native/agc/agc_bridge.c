// Pont entre yaAGC (Virtual AGC, agc_engine.c) et Apoapsis (C#, [LibraryImport]).
//
// yaAGC attend que l'intégrateur fournisse les entrées/sorties de canaux
// (normalement des sockets vers yaDSKY & co., cf. SocketAPI.c). Ici on les
// remplace par une file de sorties lue par le jeu et des fonctions d'entrée
// directes : pas de socket, pas de thread, l'AGC avance quand le jeu l'appelle.

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "agc_engine.h"

#define OUT_QUEUE 4096

typedef struct
{
  agc_t agc;                    // en premier : agc_t* <-> Bridge* par simple cast
  int out_channel[OUT_QUEUE];
  int out_value[OUT_QUEUE];
  int out_head, out_count;
} Bridge;

// --- Fonctions exigées par agc_engine.c ----------------------------------

void
ChannelOutput (agc_t *State, int Channel, int Value)
{
  Bridge *b = (Bridge *) State;
  // Canaux à usage interne au CPU (comme SocketAPI.c).
  if (Channel == 7)
    {
      State->InputChannel[7] = State->OutputChannel7 = (Value & 0160);
      return;
    }
  if (Channel == 013 && 0600 == (0600 & Value) && !CmOrLm)
    {
      State->Erasable[0][042] = LastRhcPitch;
      State->Erasable[0][043] = LastRhcYaw;
      State->Erasable[0][044] = LastRhcRoll;
    }
  if (b->out_count == OUT_QUEUE)       // file pleine : on perd la plus ancienne
    {
      b->out_head = (b->out_head + 1) % OUT_QUEUE;
      b->out_count--;
    }
  int i = (b->out_head + b->out_count) % OUT_QUEUE;
  b->out_channel[i] = Channel;
  b->out_value[i] = Value;
  b->out_count++;
}

int ChannelInput (agc_t *State) { (void) State; return 0; }
void ChannelRoutine (agc_t *State) { (void) State; }
void ShiftToDeda (agc_t *State, int Data) { (void) State; (void) Data; }
void RequestRadarData (agc_t *State) { (void) State; }
void BacktraceAdd (agc_t *State, int Cause) { (void) State; (void) Cause; }
FILE *rfopen (const char *Filename, const char *mode) { return fopen (Filename, mode); }

// --- API exportée ---------------------------------------------------------

#define EXPORT __attribute__ ((visibility ("default")))

// Crée un AGC à partir d'une corde (.bin yaYUL). cm = 1 pour le module de
// commande (Comanche), 0 pour le LM (Luminary). NULL si la corde est illisible.
EXPORT Bridge *
agcb_create (const char *rope, int cm)
{
  Bridge *b = calloc (1, sizeof (Bridge));
  if (!b)
    return NULL;
  CmOrLm = cm;
  if (agc_engine_init (&b->agc, rope, NULL, 0))
    {
      free (b);
      return NULL;
    }
  return b;
}

EXPORT void agcb_destroy (Bridge *b) { free (b); }

// Exécute n cycles mémoire (MCT, 11,7 µs chacun : 85 333 par seconde).
EXPORT void
agcb_step (Bridge *b, int n)
{
  while (n-- > 0)
    agc_engine (&b->agc);
}

// Dépile une sortie de canal ; renvoie 0 si la file est vide.
EXPORT int
agcb_poll_output (Bridge *b, int *channel, int *value)
{
  if (b->out_count == 0)
    return 0;
  *channel = b->out_channel[b->out_head];
  *value = b->out_value[b->out_head];
  b->out_head = (b->out_head + 1) % OUT_QUEUE;
  b->out_count--;
  return 1;
}

// Écrit un canal d'entrée sur les bits de mask (comme un paquet yaDSKY).
EXPORT void
agcb_write_input (Bridge *b, int channel, int value, int mask)
{
  value &= 077777 & mask;
  value |= ReadIO (&b->agc, channel) & ~mask;
  WriteIO (&b->agc, channel, value);
}

EXPORT int agcb_read_channel (Bridge *b, int channel) { return ReadIO (&b->agc, channel); }

// Touche du DSKY (code 5 bits sur le canal 015) + interruption KEYRUPT1.
EXPORT void
agcb_key (Bridge *b, int code)
{
  WriteIO (&b->agc, 015, code & 037);
  b->agc.InterruptRequests[5] = 1;
}

// Touche PRO (canal 032 bit 14, actif à 0).
EXPORT void
agcb_pro (Bridge *b, int pressed)
{
  agcb_write_input (b, 032, pressed ? 0 : 020000, 020000);
}

// Impulsion sur un compteur (PIPA, CDU…) : type = 0 PINC, 1 PCDU, 2 MINC, 3 MCDU…
EXPORT void agcb_counter (Bridge *b, int counter, int type) { UnprogrammedIncrement (&b->agc, counter, type); }

// Mémoire effaçable (banque 0..7, adresse 0..0377).
EXPORT int agcb_read_erasable (Bridge *b, int bank, int addr) { return b->agc.Erasable[bank & 7][addr & 0377]; }
EXPORT void agcb_write_erasable (Bridge *b, int bank, int addr, int value) { b->agc.Erasable[bank & 7][addr & 0377] = value & 077777; }

// Liaison montante (canal fictif 0173 → INLINK + UPRUPT), pour le « uplink » sol.
EXPORT void
agcb_uplink (Bridge *b, int value)
{
  b->agc.Erasable[0][RegINLINK] = value & 077777;
  b->agc.InterruptRequests[7] = 1;
}
