using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Base class of every script that gives a toy an extra behaviour (flying, climbing, carrying, playing dead...).
/// All of them live on the SAME prefab as the Player script and talk to it through "Toy".
/// </summary>
public abstract class ToyAbility : NetworkBehaviour
{
    private Player toy;

    // The Player (core) script on this toy
    protected Player Toy
    {
        get
        {
            if (toy == null) toy = GetComponent<Player>();
            return toy;
        }
    }
}
