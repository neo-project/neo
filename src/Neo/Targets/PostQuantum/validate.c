// SPDX-License-Identifier: Apache-2.0
// Public operations on the pinned SQIsign p324_3 reference types.
#include <encoded_sizes.h>
#include <verification.h>

_Static_assert(PUBLICKEY_BYTES == 83 && SIGNATURE_BYTES == 200 && SECRETKEY_BYTES == 270,
               "Unexpected SQIsign parameter set");

// Test for order 2^130 with public, fixed-length doubling chains.
static int has_challenge_order(const ec_point_t *point, ec_curve_t *curve)
{
    ec_point_t multiple;
    ec_dbl_iter(&multiple, CHALLENGE_BITS + EC_EXTRA_TORSION - 1, point, curve);
    if (ec_is_zero(&multiple))
        return 0;
    ec_dbl(&multiple, &multiple, curve);
    return ec_is_zero(&multiple) != 0;
}

// The managed caller has checked length, canonical field encoding and direct hint.
SQISIGN_API int neo_sqisign_validate(const unsigned char *bytes)
{
    public_key_t pk = { 0 };
    public_key_from_bytes(&pk, bytes);
    if (!ec_curve_verify_A(&pk.curve.A) || fp2_is_zero(&pk.curve.A) ||
        (fp2_is_square(&pk.curve.A) != 0) != (pk.hint_pk & 1))
        return 0;
    ec_basis_t basis;
    if (!ec_curve_to_basis_2f_from_hint(&basis, &pk.curve, CHALLENGE_BITS + EC_EXTRA_TORSION, pk.hint_pk))
        return 0;
    return has_challenge_order(&basis.P, &pk.curve) &&
           has_challenge_order(&basis.Q, &pk.curve) &&
           has_challenge_order(&basis.PmQ, &pk.curve);
}
