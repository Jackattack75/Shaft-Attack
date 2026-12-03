#ifndef SHAFT_ATTACK_DARK_INCLUDED
#define SHAFT_ATTACK_DARK_INCLUDED

// Shaft Attack: daylight underground (12-02, Jack: no light in the caves unless the miner's headlamp points there,
// "sort of dark"). The sky's light and the sun fade out with depth below the ground, so caves and dug holes are lit
// only by lamps. Used by ShaftAttack/Triplanar Rock and ShaftAttack/Digby Lit; SmoothTerrain sets _ShaftDark:
//   x = the height it starts getting dark at (a little under the lowest ground)
//   y = over how many metres below that the sky's light fades out (0 or less = no darkness at all)
//   z = how much of the sky's light is left deep down
//   w = over how many metres the sunlight fades out (shadows already stop most of it; this catches the rest, such as
//       rock further from the camera than the sun's shadows reach)

float4 _ShaftDark;

// How much of the sky's light (ambient and reflections) reaches this point.
half ShaftSky(float3 positionWS)
{
    if (_ShaftDark.y <= 0.0) return 1.0;
    half t = saturate((_ShaftDark.x - positionWS.y) / _ShaftDark.y);
    return lerp(1.0, _ShaftDark.z, t * t * (3.0 - 2.0 * t));
}

// How much sunlight reaches this point.
half ShaftSun(float3 positionWS)
{
    if (_ShaftDark.y <= 0.0) return 1.0;
    half t = saturate((_ShaftDark.x - positionWS.y) / max(_ShaftDark.w, 0.01));
    return 1.0 - t * t * (3.0 - 2.0 * t);
}

#endif
