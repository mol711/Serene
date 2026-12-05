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
