#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Menu: Sound > 1 Move Sounds To Resources
/// Moves (not copies) your sound files from Assets/Music into Assets/Resources/Sounds and gives them the names the game looks for.
/// The files keep their GUIDs, so nothing that already uses them breaks. Files that are not in the list stay where they are.
/// Run it again later for new files: a file that is already moved is skipped.
/// </summary>
public static class SoundSetupEditor
{
    private const string From = "Assets/Music/";
    private const string To = "Assets/Resources/Sounds/";

    // old file name (in Assets/Music)  ->  new name (no extension)
    private static readonly string[,] Map =
    {
        { "hatch-open.mp3", "hatch_open" },
        { "attic_hatch_open.mp3", "hatch_open_1" },
        { "hatch-close.mp3", "hatch_close" },
        { "door_close.mp3", "door_close" },
        { "delivery_put_down.mp3", "item_placed" },
        { "wrong_item_refuse.mp3", "item_refused" },
        { "homework_written.mp3", "homework_done" },
        { "prop_knock_impact.mp3", "prop_impact" },
        { "revive_station.mp3", "toy_revive" },
        { "toy_interact.mp3", "toy_interact" },
        { "Toy_Thrown_Outside.mp3", "toy_thrown_out" },
        { "fail.mp3", "result_fail" },
        { "ilikeit.mp3", "result_success" },
        { "Cat_Alert.wav", "cat_alert" },
        { "Cat_Alert2.mp3", "cat_alert_1" },
        { "Cat_Alert3.mp3", "cat_alert_2" },
        { "Cat-hit.mp3", "cat_attack" },
        { "Giraff_Footsteps.mp3", "toy_footstep_giraffe" },
        { "Fariy_Footsteps.mp3", "toy_footstep_fairy" },
        { "Robot_Footsteps.mp3", "toy_footstep_robot" },
        { "bunny_footstep.wav", "toy_footstep_bunny" },
        { "Giraffe, fall.wav", "toy_fall_giraffe" },
        { "fariy-fall.mp3", "toy_fall_fairy" },
        { "robot_fall.wav", "toy_fall_robot" },
        { "Bunny-fall.mp3", "toy_fall_bunny" },
        { "Fariy_wing.mp3", "toy_ability_fairy" },
        { "cat-toy.mp3", "losttoy_walk" },
        { "ball_throw.mp3", "ball_throw" },
        { "cat_footstep.mp3", "cat_footstep" },
        { "cat_idle_meow.mp3", "cat_meow" },
        { "furniture_put_back.mp3", "furniture_placed" },
        { "hamster_happy.mp3", "hamster_happy" },
        { "hamster_refuse.mp3", "hamster_refuse" },
        { "journal_open.mp3", "journal_open" },
        { "lost_hamster_squeak.mp3", "lost_hamster_squeak" },
        { "mother_alert.mp3", "mother_alert" },
        { "mother_footstep.mp3", "mother_footstep" },
        { "mother_pickup.mp3", "mother_pickup" },
        { "robot_hand_extend.mp3", "robot_hand_extend" },
        { "skateboard_roll.mp3", "skateboard_roll" },
        { "task_message.mp3", "task_notification" },
        { "ui_button_click.mp3", "ui_click" },
    };

    [MenuItem("Sound/1 Move Sounds To Resources")]
    public static void MoveSounds()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Resources")) AssetDatabase.CreateFolder("Assets", "Resources");
        if (!AssetDatabase.IsValidFolder("Assets/Resources/Sounds")) AssetDatabase.CreateFolder("Assets/Resources", "Sounds");

        int moved = 0, missing = 0;
        string log = "";
        for (int i = 0; i < Map.GetLength(0); i++)
        {
            string oldPath = From + Map[i, 0];
            string newPath = To + Map[i, 1] + Path.GetExtension(Map[i, 0]);

            if (AssetDatabase.LoadAssetAtPath<AudioClip>(oldPath) == null) { missing++; continue; }
            if (AssetDatabase.LoadAssetAtPath<AudioClip>(newPath) != null) { log += "skipped (exists): " + newPath + "\n"; continue; }

            string error = AssetDatabase.MoveAsset(oldPath, newPath);
            if (string.IsNullOrEmpty(error)) { moved++; log += Map[i, 0] + "  ->  " + newPath + "\n"; }
            else log += "FAILED " + oldPath + ": " + error + "\n";
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"Sound setup: {moved} file(s) moved, {missing} not found in Assets/Music (fine if not added yet).\n{log}");
    }
}
#endif
