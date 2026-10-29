#!/bin/bash
# Run any server module on one Euler GPU in the container (from server/), e.g.:
#   sbatch -J depths puffin_fusion/gpu_module.sbatch splat_gaussians.render_depths <args>
#SBATCH -A ls_polle
#SBATCH --gpus=1
#SBATCH --cpus-per-task=4
#SBATCH --mem-per-cpu=8G
#SBATCH --time=0:30:00
#SBATCH --output=outputs/slurm/%x-%j.out
set -euo pipefail
REPO=$(cd .. && pwd)
apptainer exec --nv --bind "$REPO:/workspace" --bind "$SCRATCH" --bind "$TMPDIR" \
    --env PYTHONPATH=$SCRATCH/gsplat_lib,TORCH_EXTENSIONS_DIR=$SCRATCH/torch_ext,TMPDIR=$TMPDIR,TORCH_CUDA_ARCH_LIST="7.5;8.0;8.6;8.9;12.0" \
    --pwd /workspace/server "$SCRATCH/vrwd-puffin.sif" \
    python -m "$@"
