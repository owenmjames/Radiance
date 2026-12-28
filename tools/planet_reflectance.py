"""Audit diffuse RGB priors from local Unity materials. Requires UnityPy and NumPy."""
from pathlib import Path
import sys

import numpy as np
import UnityPy


def mean_reflectance(texture):
    rgb = np.asarray(texture.image)[::4, ::4, :3] / 255.
    if texture.m_ColorSpace == 1:
        rgb = np.where(rgb <= .04045, rgb / 12.92, ((rgb + .055) / 1.055) ** 2.4)
    return rgb.mean(axis=(0, 1))


def main(path):
    env = UnityPy.load(str(path))
    for obj in env.objects:
        if obj.type.name != 'MeshRenderer':
            continue
        renderer = obj.read()
        if not renderer.m_Materials:
            continue
        go = renderer.m_GameObject.read()
        if go.m_Name != 'SolidPlanet':
            continue
        parent = go.m_Component[0].component.read().m_Father.read().m_GameObject.read()
        material = renderer.m_Materials[0].read()
        if not material.m_Name.endswith(('_KAL', '_ARG')):
            continue
        maps = dict(material.m_SavedProperties.m_TexEnvs)
        rgb = np.mean([mean_reflectance(maps[key].m_Texture.read())
                       for key in ('_TexBiome1DiffSpec', '_TexBiome2DiffSpec')], axis=0)
        print(parent.m_Name, material.m_Name, rgb.round(5))


if __name__ == '__main__':
    main(Path(sys.argv[1]) if len(sys.argv) > 1 else Path.home() /
         '.local/share/Steam/steamapps/common/FlightOfNova/FlightOfNova_Data/sharedassets1.assets')
