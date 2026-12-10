using System;
using UnityEngine;

public enum CharacterAction
{
    Idle,
    Walking,
    Sitting,
    Working,
    Gesturing
}

[Serializable]
public sealed class CharacterAnimationSettings
{
    public string idle = "Base Layer.Idle";
    public string walking = "Base Layer.Walking";
    public string sitting = "Base Layer.Sitting";
    public string working = "Base Layer.Working";
    public string sitDown = "Base Layer.SitDown";
    public string standUp = "Base Layer.StandUp";
    // Optional motions for the sitting flow. Each is used only when the Animator Controller has the state;
    // otherwise the character turns by code as before. The body rotation is baked into the pose (the clip turns
    // the body, not the GameObject); the controller hands it over to the GameObject when the clip ends.
    // Right = clockwise seen from above (the body turns to its right). Left states are usually the Right clip
    // mirrored (AnimatorStateAssigner creates them so).
    public string turnRight90 = "Base Layer.TurnRight90";       // standing, in place
    public string turnLeft90 = "Base Layer.TurnLeft90";
    public string turn180 = "Base Layer.Turn180";
    public string seatTurnRight90 = "Base Layer.SeatTurnRight90"; // seated, on the seat
    public string seatTurnLeft90 = "Base Layer.SeatTurnLeft90";
    [Min(0f)] public float crossFadeSeconds = 0.15f;

    public string StateName(CharacterAction action)
    {
        return action switch
        {
            CharacterAction.Idle => idle,
            CharacterAction.Walking => walking,
            CharacterAction.Sitting => sitting,
            CharacterAction.Working => working,
            _ => null
        };
    }

    public int StateHash(CharacterAction action)
    {
        string state = StateName(action);
        return string.IsNullOrWhiteSpace(state) ? 0 : Animator.StringToHash(state);
    }
}
