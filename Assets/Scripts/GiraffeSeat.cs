using UnityEngine;

/// <summary>
/// The Giraffe's ability: she is a ladder. The other toys climb on her (C, see ToyClimber) and ride on this seat.
/// Goes on the GIRAFFE prefab only.
///
/// Setup: create an empty child on top of the Giraffe's back / head (high enough that a toy's body sits
/// above her) and drag it into "Seat Point".
/// </summary>
public class GiraffeSeat : MonoBehaviour
{
    [SerializeField] private Transform seatPoint;

    public Transform SeatPoint => seatPoint;

    private void OnDrawGizmosSelected()
    {
        if (seatPoint == null) return;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(seatPoint.position, 0.25f);
    }
}
