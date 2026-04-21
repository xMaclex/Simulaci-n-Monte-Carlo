#!/bin/bash
ffmpeg -y -framerate 8 -i frame_%04d.ppm -vf 'fps=8,scale=320:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse' simulacion.gif
ffmpeg -y -framerate 10 -i frame_%04d.ppm -vf 'format=yuv420p' simulacion.mp4
